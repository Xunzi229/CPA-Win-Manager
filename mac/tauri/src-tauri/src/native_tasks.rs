use std::path::PathBuf;
use std::process::Stdio;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;

use serde_json::{json, Value};
use tauri::{AppHandle, Manager};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader, Lines};
use tokio::process::{Child, ChildStdin, ChildStdout};
use tokio::sync::Notify;

use crate::commands::normalize_repository;
use crate::state::{commit_config, ActiveJob, AppState, JobQueue, SavedConfig};

static NEXT_JOB_SEQ: AtomicU64 = AtomicU64::new(1);

pub struct PersistentWorker {
    child: Child,
    stdin: ChildStdin,
    stdout: Lines<BufReader<ChildStdout>>,
    diagnostics: tokio::task::JoinHandle<String>,
}

pub async fn shutdown_persistent_worker(app: &AppHandle) {
    let state = app.state::<AppState>();
    let worker = state.persistent_worker.lock().await.take();
    if let Some(PersistentWorker { mut child, stdin, stdout, diagnostics }) = worker {
        drop(stdin);
        drop(stdout);
        if let Err(error) = child.wait().await { eprintln!("[退出] {error}"); }
        let _ = diagnostics.await;
    }
}

fn worker_path(app: &AppHandle) -> Result<PathBuf, String> {
    let bundled = app.path().resource_dir().map_err(|error| error.to_string())?.join("cpa-native-worker");
    if bundled.is_file() {
        return Ok(bundled);
    }
    let development = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("resources/cpa-native-worker");
    if cfg!(debug_assertions) && development.is_file() {
        return Ok(development);
    }
    Err("缺少原生业务组件，请重新安装完整的 Mac 应用包。".into())
}

pub fn request(app: &AppHandle, cfg: &SavedConfig, scope: &str, action: &str, body: Value) -> Value {
    let executable = std::env::current_exe().unwrap_or_default();
    let source = if cfg!(debug_assertions) {
        PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .ancestors()
            .nth(2)
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from("."))
    } else {
        executable
            .ancestors()
            .nth(3)
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from("."))
    };
    let _ = app;
    json!({"config": cfg, "generation":cfg.generation, "scope": scope, "action": action, "body": body, "source_root": source})
}

fn normalize_cmp_path(raw: &str) -> String {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return String::new();
    }
    let expanded = crate::state::expand_tilde(trimmed);
    let resolved = std::fs::canonicalize(&expanded).unwrap_or(expanded);
    let text = resolved.to_string_lossy().to_string();
    if text.len() > 1 {
        text.trim_end_matches('/').to_string()
    } else {
        text
    }
}

fn apply_event(cfg: &mut SavedConfig, event: &Value) -> Result<(), String> {
    match event["type"].as_str().unwrap_or("") {
        "record" => {
            let records = if event["mode"] == "portable" { &mut cfg.portable } else { &mut cfg.packages };
            if let Some(index) = records.iter().position(|record| record.id == event["id"] && record.repository == event["repository"]) {
                if let Some(target) = event["value"]["repository"].as_str() {
                    let repo = normalize_repository(target)?;
                    if records.iter().any(|r| r.id != event["id"] && normalize_repository(&r.repository).ok().is_some_and(|v| v.eq_ignore_ascii_case(&repo))) {
                        return Err(format!("迁移后的 GitHub 地址已由另一行使用：{repo}"));
                    }
                    records[index].repository = repo;
                }
                let record = &mut records[index];
                match event["value"]["prerelease_once"].as_bool() {
                    Some(true) if !record.prerelease_once => {
                        record.regular_release = Some(Box::new(record.clone()));
                        record.prerelease_once = true;
                    }
                    Some(false) => record.restore_regular_release(),
                    _ => {}
                }
                let mut value = serde_json::to_value(&*record).map_err(|error| error.to_string())?;
                for field in ["local", "latest", "asset", "update", "selected_tag", "selected_asset", "preferred_asset", "installed_id", "installed_name", "installed_version", "installed_dir", "installed_auto_disabled"] {
                    if let Some(update) = event["value"].get(field) {
                        value[field] = update.clone();
                    }
                }
                let mut updated: crate::state::SoftwareRecord = serde_json::from_value(value).map_err(|error| error.to_string())?;
                updated.regular_release = record.regular_release.take();
                *record = updated;
            }
        }
        "project" => {
            let key = event["key"].as_str().ok_or("业务组件返回了无效项目。")?;
            let directory = if key == "cli" { &cfg.cli_directory } else { &cfg.plus_directory };
            let expected = normalize_cmp_path(directory);
            let actual = normalize_cmp_path(event["directory"].as_str().unwrap_or(""));
            if expected == actual {
                let mut current = cfg.project_status.get(key).cloned().unwrap_or_else(|| json!({}));
                if let Some(fields) = event["value"].as_object() {
                    for (field, update) in fields { current[field] = update.clone(); }
                } else {
                    current = event["value"].clone();
                }
                cfg.project_status.insert(key.into(), current);
            }
        }
        "download" => {
            cfg.downloaded_files.retain(|entry| entry["path"] != event["path"]);
            cfg.downloaded_files.push(json!({"path": event["path"], "sha256": event["sha256"]}));
        }
        "done" => {
            if let Some(removed) = event["result"]["removed_paths"].as_array() {
                cfg.downloaded_files.retain(|entry| !removed.contains(&entry["path"]));
            }
        }
        _ => {}
    }
    Ok(())
}

async fn handle_worker_event(app: &AppHandle, request: &Value, event: &Value, job_id: Option<&str>) -> Result<(), String> {
    let state = app.state::<AppState>();
    if matches!(event["type"].as_str(), Some("record" | "project" | "download" | "done")) {
        let mut cfg = state.config.lock().map_err(|error| error.to_string())?;
        let mut draft = cfg.clone();
        if request["generation"] != cfg.generation && matches!(event["type"].as_str(), Some("record" | "project")) {
            let mut local_event = event.clone();
            if let Some(fields) = local_event["value"].as_object_mut() {
                fields.retain(|key, _| matches!(key.as_str(), "local" | "installed" | "service" | "is_running" | "installed_version"));
            }
            apply_event(&mut draft, &local_event)?;
        } else {
            apply_event(&mut draft, event)?;
        }
        commit_config(&mut cfg, draft)?;
    }
    if matches!(event["type"].as_str(), Some("progress" | "check_finished" | "transfer" | "commit")) {
        if let Some(id) = job_id {
            let mut jobs = state.job.lock().map_err(|error| error.to_string())?;
            if let Some(job) = jobs.get_mut(id).filter(|job| !job.done) {
                if event["type"] == "commit" {
                    job.committing = event["active"].as_bool().unwrap_or(false);
                    job.paused = false;
                }
                if event["type"] == "transfer" {
                    job.transfer = serde_json::from_value(event["transfer"].clone()).map_err(|e| e.to_string())?;
                }
                if let Some(progress) = event["progress"].as_f64() { job.progress = progress.clamp(0.0, 100.0) as u32; }
                if let Some(line) = event["line"].as_str() { job.push_line(line.into()); }
                if let Some(row_id) = event["id"].as_str() { job.checked_ids.push(row_id.into()); }
            }
        }
    }
    Ok(())
}

fn worker_result(event: &Value) -> Result<Value, String> {
    if let Some(message) = event["error"].as_str() {
        let category = event["category"].as_str().unwrap_or("操作");
        return Err(format!("[{category}] {message}"));
    }
    Ok(event["result"].clone())
}

async fn run(app: &AppHandle, request: Value, job_id: Option<&str>) -> Result<Value, String> {
    let id = job_id.ok_or("缺少任务标识。")?;
    let state = app.state::<AppState>();
    let notify = {
        let jobs = state.job.lock().map_err(|error| error.to_string())?;
        let job = jobs.get(id).ok_or("任务不存在。")?;
        if job.cancelled.load(Ordering::SeqCst) { return Err("任务已取消。".into()); }
        job.control_changed.clone()
    };
    let updating = request["action"] == "install_manager";
    let mut child = tokio::process::Command::new(worker_path(app)?)
        .kill_on_drop(!updating)
        .stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped())
        .spawn().map_err(|error| format!("启动原生业务组件失败：{error}"))?;
    let mut input = child.stdin.take().ok_or("无法连接业务组件。")?;
    if let Err(error) = input.write_all(format!("{request}\n").as_bytes()).await {
        let _ = child.kill().await;
        return Err(error.to_string());
    }
    let stderr = match child.stderr.take() {
        Some(stderr) => stderr,
        None => {
            let _ = child.kill().await;
            return Err("无法读取组件诊断。".into());
        }
    };
    let diagnostics = tokio::spawn(async move {
        let mut lines = BufReader::new(stderr).lines();
        let mut output = String::new();
        while let Ok(Some(line)) = lines.next_line().await {
            if output.len() < 8192 { output.push_str(&line); output.push('\n'); }
        }
        output
    });
    let stdout = match child.stdout.take() {
        Some(stdout) => stdout,
        None => {
            diagnostics.abort();
            let _ = child.kill().await;
            return Err("无法读取组件输出。".into());
        }
    };
    let mut lines = BufReader::new(stdout).lines();
    let mut result = None;
    let mut failure = None;
    loop {
        tokio::select! {
            line = lines.next_line() => {
                let line = match line {
                    Ok(Some(line)) => line,
                    Ok(None) => break,
                    Err(error) => {
                        failure.get_or_insert(error.to_string());
                        break;
                    }
                };
                let Ok(event) = serde_json::from_str::<Value>(&line) else { continue };
                if let Err(error) = handle_worker_event(app, &request, &event, job_id).await {
                    if failure.is_none() {
                        failure = Some(error);
                        let _ = input.write_all(b"cancel\n").await;
                    }
                }
                if event["type"] == "done" {
                    result = Some(worker_result(&event));
                    break;
                }
            }
            _ = notify.notified() => {
                let command = {
                    let jobs = state.job.lock().map_err(|error| error.to_string())?;
                    let job = jobs.get(id).ok_or("任务不存在。")?;
                    if job.cancelled.load(Ordering::SeqCst) || failure.is_some() {
                        "cancel\n"
                    } else if job.paused { "pause\n" } else { "resume\n" }
                };
                let _ = input.write_all(command.as_bytes()).await;
                let _ = input.flush().await;
            }
        }
    }
    drop(lines);
    drop(input);
    if updating && result.as_ref().is_some_and(|value| matches!(value, Ok(data) if data["restart"] == true)) {
        return Ok(json!({"restart": true}));
    }
    let status = child.wait().await.map_err(|error| error.to_string())?;
    let diagnostic = diagnostics.await.unwrap_or_default();
    if let Some(error) = failure { return Err(error); }
    if let Some(outcome) = result {
        if updating && outcome.is_ok() { return Err("管理器更新未完成重启交接。".into()); }
        return outcome;
    }
    if !status.success() { return Err(format!("业务组件异常退出：{status} {diagnostic}")); }
    Err(format!("业务组件未返回操作结果。{diagnostic}"))
}

async fn spawn_persistent_worker(app: &AppHandle) -> Result<PersistentWorker, String> {
    let mut child = tokio::process::Command::new(worker_path(app)?)
        .arg("--persistent")
        .kill_on_drop(true)
        .stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped())
        .spawn().map_err(|error| format!("启动原生业务组件失败：{error}"))?;
    let stdin = child.stdin.take().ok_or("无法连接业务组件。")?;
    let stderr = child.stderr.take().ok_or("无法读取组件诊断。")?;
    let stdout = child.stdout.take().ok_or("无法读取组件输出。")?;
    let diagnostics = tokio::spawn(async move {
        let mut lines = BufReader::new(stderr).lines();
        let mut output = String::new();
        while let Ok(Some(line)) = lines.next_line().await {
            if output.len() < 8192 { output.push_str(&line); output.push('\n'); }
        }
        output
    });
    Ok(PersistentWorker {
        child,
        stdin,
        stdout: BufReader::new(stdout).lines(),
        diagnostics,
    })
}

async fn call_persistent_once(app: &AppHandle, worker: &mut PersistentWorker, request: &Value) -> Result<Value, String> {
    let mut failure = None;
    let payload = format!("{request}\n");
    worker.stdin.write_all(payload.as_bytes()).await.map_err(|e| e.to_string())?;
    worker.stdin.flush().await.map_err(|e| e.to_string())?;
    loop {
        let Some(line) = worker.stdout.next_line().await.map_err(|e| e.to_string())? else {
            return Err("原生业务组件连接已关闭。".into());
        };
        if line.trim().is_empty() {
            continue;
        }
        let Ok(event) = serde_json::from_str::<Value>(&line) else {
            continue;
        };
        if let Err(error) = handle_worker_event(app, request, &event, None).await {
            failure.get_or_insert(error);
        }
        if event["type"] == "done" {
            if let Some(error) = failure { return Err(error); }
            return worker_result(&event);
        }
    }
}

pub async fn call(app: &AppHandle, request: Value) -> Result<Value, String> {
    let state = app.state::<AppState>();
    let _activity = state.lifecycle.enter()?;
    let mutating = matches!(request["action"].as_str(), Some("select_release" | "clean_downloads"
        | "clear_backups" | "uninstall" | "save_key" | "reset_key" | "open_config"));
    let _file_operation = if mutating {
        Some(state.file_operation.try_lock().map_err(|_| "请等待文件操作完成。")?)
    } else { None };
    let mut guard = state.persistent_worker.lock().await;
    for attempt in 0..2 {
        if guard.is_none() {
            *guard = Some(spawn_persistent_worker(app).await?);
        }
        let worker = guard.as_mut().ok_or("原生业务组件不可用。")?;
        match call_persistent_once(app, worker, &request).await {
            Ok(val) => return Ok(val),
            Err(err) => {
                let worker_dead = guard.as_mut().and_then(|w| w.child.try_wait().ok().flatten()).is_some()
                    || err.contains("连接已关闭")
                    || err.contains("Broken pipe");
                if worker_dead && attempt == 0 && !mutating {
                    *guard = None;
                    continue;
                }
                if worker_dead {
                    *guard = None;
                }
                return Err(err);
            }
        }
    }
    Err("原生业务组件无响应。".into())
}

pub(crate) fn enqueue_job(jobs: &mut JobQueue, identity: String, request: Value) -> Result<Option<Value>, String> {
    if jobs.stopping { return Err("管理器正在退出。".into()); }
    let queued = jobs.has_unfinished();
    if queued && request["action"] != "check" {
        return Err("已有任务正在执行，请等待完成或取消。".into());
    }
    let page = request["mode"].as_str().or_else(|| request["key"].as_str()).unwrap_or("manager").to_owned();
    let mut payload = Some(request);
    jobs.items.push_back(ActiveJob {
        id: identity,
        page,
        paused: false,
        committing: false,
        done: false,
        queued,
        error: String::new(),
        progress: 0,
        transfer: None,
        lines: vec![if queued { "已加入检查队列，等待当前任务完成…" } else { "任务已开始。" }.into()],
        checked_ids: Vec::new(),
        line_offset: 0,
        cancelled: Arc::new(AtomicBool::new(false)),
        control_changed: Arc::new(Notify::new()),
        request: if queued { payload.take() } else { None },
    });
    Ok(payload)
}

pub(crate) fn finish_and_take_next(jobs: &mut JobQueue, identity: &str, result: Result<(), String>) -> Option<(String, Value)> {
    if let Some(job) = jobs.get_mut(identity) {
        job.done = true;
        job.paused = false;
        job.committing = false;
        job.transfer = None;
        job.queued = false;
        job.request = None;
        if let Err(error) = result {
            job.error = error.clone();
            job.push_line(error);
        } else {
            job.progress = 100;
            job.push_line("任务完成。".into());
        }
    }
    jobs.prune_finished();
    while let Some(pos) = jobs.items.iter().position(|job| !job.done && job.queued) {
        let job = &mut jobs.items[pos];
        if job.cancelled.load(Ordering::SeqCst) {
            job.done = true;
            job.queued = false;
            job.request = None;
            job.error = "排队检查已取消。".into();
            job.push_line("排队检查已取消。".into());
            continue;
        }
        job.queued = false;
        job.push_line("任务已开始。".into());
        if let Some(request) = job.request.take() {
            return Some((job.id.clone(), request));
        }
        job.done = true;
        job.error = "任务请求无效。".into();
    }
    None
}

pub fn start(app: AppHandle, request: Value) -> Result<Value, String> {
    let manager_update = request["action"] == "install_manager";
    let state = app.state::<AppState>();
    let activity = if manager_update {
        (None, Some(state.lifecycle.exclusive()?))
    } else {
        (Some(state.lifecycle.enter()?), None)
    };
    worker_path(&app)?;
    let seq = NEXT_JOB_SEQ.fetch_add(1, Ordering::Relaxed);
    let identity = format!("{}-{seq}", chrono::Utc::now().timestamp_nanos_opt().unwrap_or(0));
    let (immediate, file_operation) = {
        let mut jobs = state.job.lock().map_err(|error| error.to_string())?;
        let file_operation = if jobs.has_unfinished() {
            None
        } else {
            Some(state.file_operation.clone().try_lock_owned().map_err(|_| "请等待文件操作完成。")?)
        };
        (enqueue_job(&mut jobs, identity.clone(), request)?, file_operation)
    };
    let queued = immediate.is_none();
    let response = json!({"job_id": identity, "queued": queued});
    let Some(mut current_request) = immediate else { return Ok(response); };
    let mut current_id = identity;
    tauri::async_runtime::spawn(async move {
        let _activity = activity;
        let _file_operation = file_operation;
        loop {
            let outcome = run(&app, current_request, Some(&current_id)).await.map(|_| ());
            let restart = manager_update && outcome.is_ok();
            let state = app.state::<AppState>();
            let next = state.job.lock().ok().and_then(|mut jobs| finish_and_take_next(&mut jobs, &current_id, outcome));
            if restart { crate::lifecycle::restart_ready(&app).await; break; }
            let Some((next_id, mut next_request)) = next else { break };
            if let Ok(cfg) = state.config.lock() {
                let mut current = cfg.clone();
                current.restore_regular_releases();
                next_request["generation"] = json!(current.generation);
                next_request["config"] = json!(current);
            }
            current_id = next_id;
            current_request = next_request;
        }
    });
    Ok(response)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn download_events_track_exact_files_and_cleanup_removes_only_reported_paths() {
        let mut cfg = SavedConfig::default();
        apply_event(&mut cfg, &json!({"type":"download", "path":"/tmp/test.dmg", "sha256":"abc"})).unwrap();
        apply_event(&mut cfg, &json!({"type":"download", "path":"/tmp/other.dmg", "sha256":"def"})).unwrap();
        apply_event(&mut cfg, &json!({"type":"done", "result":{"removed_paths":["/tmp/test.dmg"]}})).unwrap();
        assert_eq!(cfg.downloaded_files.len(), 1);
        assert_eq!(cfg.downloaded_files[0]["path"], "/tmp/other.dmg");
    }

    #[test]
    fn project_events_do_not_overwrite_changed_directory() {
        let mut cfg = SavedConfig::default();
        apply_event(&mut cfg, &json!({"type":"project", "key":"cli", "directory":"/different", "value":{"latest":"1.0.0"}})).unwrap();
        assert!(cfg.project_status.is_empty());
    }

    #[test]
    fn project_events_merge_fields_including_last_check() {
        let mut cfg = SavedConfig::default();
        let dir = crate::state::expand_tilde(&cfg.cli_directory).to_string_lossy().to_string();
        apply_event(&mut cfg, &json!({"type":"project", "key":"cli", "directory": dir, "value":{"latest":"1.0.0", "last_check": 1000.0}})).unwrap();
        assert_eq!(cfg.project_status["cli"]["last_check"], 1000.0);
        apply_event(&mut cfg, &json!({"type":"project", "key":"cli", "directory": dir, "value":{"service":"running"}})).unwrap();
        assert_eq!(cfg.project_status["cli"]["latest"], "1.0.0");
        assert_eq!(cfg.project_status["cli"]["last_check"], 1000.0);
        assert_eq!(cfg.project_status["cli"]["service"], "running");
    }

    #[test]
    fn release_preferences_default_and_persist_without_overwriting_latest() {
        let mut cfg = SavedConfig::default();
        let record: crate::state::SoftwareRecord = serde_json::from_value(json!({
            "id":"test", "name":"Test", "repository":"example/test", "directory":"/tmp/tool", "preserve":"",
            "latest":"v3", "asset":"auto.dmg", "local":"v1", "update":true
        })).unwrap();
        assert!(record.selected_tag.is_empty());
        assert!(record.selected_asset.is_empty());
        assert!(record.preferred_asset.is_empty());
        cfg.packages.push(record);
        apply_event(&mut cfg, &json!({"type":"record", "mode":"package", "id":"test", "repository":"example/test",
            "value":{"selected_tag":"v2", "selected_asset":"manual.zip", "preferred_asset":"manual.zip", "asset":"manual.zip"}})).unwrap();
        let restored: SavedConfig = serde_json::from_str(&serde_json::to_string(&cfg).unwrap()).unwrap();
        assert_eq!(restored.packages[0].selected_tag, "v2");
        assert_eq!(restored.packages[0].selected_asset, "manual.zip");
        assert_eq!(restored.packages[0].preferred_asset, "manual.zip");
        assert_eq!(restored.packages[0].latest, "v3");
        apply_event(&mut cfg, &json!({"type":"record", "mode":"package", "id":"test", "repository":"different/test",
            "value":{"selected_tag":"v4", "selected_asset":"wrong.zip"}})).unwrap();
        assert_eq!(cfg.packages[0].selected_tag, "v2");
    }

    #[test]
    fn repository_transfer_survives_a_temporary_prerelease_check() {
        let mut cfg = SavedConfig::default();
        cfg.packages.push(serde_json::from_value(json!({
            "id":"app", "name":"App", "repository":"old/app", "directory":"", "preserve":"",
            "latest":"v1", "asset":"app.dmg", "local":"v1", "update":false
        })).unwrap());
        let target = "https://github.com/new/app";
        let preview = json!({"type":"record", "mode":"package", "id":"app", "repository":"old/app",
            "value":{"repository":target, "latest":"v2-beta", "selected_tag":"v2-beta", "prerelease_once":true}});
        apply_event(&mut cfg, &preview).unwrap();
        apply_event(&mut cfg, &json!({"type":"record", "mode":"package", "id":"app", "repository":target,
            "value":{"selected_asset":"beta.dmg"}})).unwrap();
        assert_eq!(cfg.packages[0].selected_asset, "beta.dmg");
        assert!(cfg.packages[0].prerelease_once && !cfg.prerelease);
        let mut saved = cfg.packages[0].clone();
        saved.restore_regular_release();
        assert_eq!(saved.repository, target);
        assert_eq!(saved.latest, "v1");
        assert!(saved.selected_asset.is_empty() && saved.selected_tag.is_empty());
        assert!(serde_json::to_value(saved).unwrap().get("prerelease_once").is_none());
        apply_event(&mut cfg, &json!({"type":"record", "mode":"package", "id":"app", "repository":target,
            "value":{"latest":"v2", "prerelease_once":false}})).unwrap();
        apply_event(&mut cfg, &preview).unwrap();
        assert_eq!(cfg.packages[0].latest, "v2");
        assert!(!cfg.packages[0].prerelease_once);
    }

    #[test]
    fn check_requests_queue_in_fifo_order_without_rejecting_and_keep_history() {
        let mut jobs = JobQueue::default();
        let first = enqueue_job(&mut jobs, "job-1".into(), json!({"scope":"software", "action":"install", "body":{"id":"a"}})).unwrap();
        assert!(first.is_some());
        assert!(!jobs.get("job-1").unwrap().queued);

        let non_check = enqueue_job(&mut jobs, "job-block".into(), json!({"scope":"software", "action":"install", "body":{"id":"b"}}));
        assert_eq!(non_check.unwrap_err(), "已有任务正在执行，请等待完成或取消。");

        let second = enqueue_job(&mut jobs, "job-2".into(), json!({"scope":"software", "action":"check", "body":{"id":"b"}})).unwrap();
        let third = enqueue_job(&mut jobs, "job-3".into(), json!({"scope":"project", "action":"check", "key":"cli"})).unwrap();
        assert!(second.is_none());
        assert!(third.is_none());
        assert!(jobs.get("job-2").unwrap().queued);
        assert!(jobs.get("job-3").unwrap().queued);
        assert_eq!(jobs.current_snapshot().unwrap().id, "job-1");

        let (next_id, next_req) = finish_and_take_next(&mut jobs, "job-1", Ok(())).expect("job-2 should start next");
        assert_eq!(next_id, "job-2");
        assert_eq!(next_req["body"]["id"], "b");
        assert!(jobs.get("job-1").unwrap().done);
        assert!(!jobs.get("job-2").unwrap().queued);
        assert!(jobs.get("job-3").unwrap().queued);
        assert_eq!(jobs.current_snapshot().unwrap().id, "job-2");

        jobs.cancel_all();
        assert!(jobs.get("job-2").unwrap().cancelled.load(Ordering::SeqCst));
        assert!(jobs.get("job-3").unwrap().done);
        assert_eq!(jobs.get("job-3").unwrap().error, "排队检查已取消。");
        assert!(finish_and_take_next(&mut jobs, "job-2", Err("任务已取消。".into())).is_none());
        assert!(!jobs.has_unfinished());
    }

    #[test]
    fn controls_target_only_one_job_and_respect_commit() {
        let mut jobs = JobQueue::default();
        enqueue_job(&mut jobs, "a".into(), json!({"action":"install","mode":"portable"})).unwrap();
        enqueue_job(&mut jobs, "b".into(), json!({"action":"check","key":"plus"})).unwrap();
        assert!(jobs.set_paused("a", true).is_err());
        jobs.get_mut("a").unwrap().transfer = Some(crate::state::RowTransfer {
            id: "row".into(), mode: "portable".into(), received: 100, total: 200
        });
        jobs.set_paused("a", true).unwrap();
        assert!(jobs.get("a").unwrap().snapshot().paused);
        jobs.cancel(Some("b"));
        assert!(jobs.get("b").unwrap().done);
        assert!(!jobs.get("a").unwrap().snapshot().cancelling);
        jobs.set_paused("a", false).unwrap();
        jobs.get_mut("a").unwrap().committing = true;
        assert!(jobs.set_paused("a", true).is_err());
        jobs.stopping = true;
        jobs.cancel_all();
        let count = jobs.get("a").unwrap().lines.len();
        jobs.cancel_all();
        assert_eq!(jobs.get("a").unwrap().lines.len(), count);
        assert!(jobs.has_unfinished());
        assert!(enqueue_job(&mut jobs, "c".into(), json!({"action":"check"})).is_err());
        finish_and_take_next(&mut jobs, "a", Ok(()));
        assert!(!jobs.has_unfinished());
    }

    #[test]
    fn project_events_match_trailing_slash_and_tilde() {
        let mut cfg = SavedConfig::default();
        let dir = format!("{}/", crate::state::expand_tilde(&cfg.cli_directory).to_string_lossy());
        apply_event(&mut cfg, &json!({"type":"project", "key":"cli", "directory": dir, "value":{"latest":"2.0.0"}})).unwrap();
        assert_eq!(cfg.project_status["cli"]["latest"], "2.0.0");
    }

    #[test]
    fn config_save_atomic_and_corrupt_backup() {
        let dir = std::env::temp_dir().join(format!("cpa-state-test-{}", std::process::id()));
        let _ = std::fs::create_dir_all(&dir);
        let cfg_file = dir.join("tauri_state.json");
        std::fs::write(&cfg_file, "{broken json").unwrap();
        let loaded = crate::state::load_config_from(&cfg_file).unwrap();
        assert!(loaded.portable.is_empty());
        let has_backup = std::fs::read_dir(&dir)
            .unwrap()
            .filter_map(|e| e.ok())
            .any(|e| e.file_name().to_string_lossy().starts_with("tauri_state.json.corrupt."));
        assert!(has_backup);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
