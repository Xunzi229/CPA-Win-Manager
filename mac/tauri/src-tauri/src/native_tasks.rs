use std::path::PathBuf;
use std::process::Stdio;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;
use std::time::Duration;

use serde_json::{json, Value};
use tauri::{AppHandle, Manager};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader, Lines};
use tokio::process::{Child, ChildStdin, ChildStdout};
use tokio::sync::Notify;

use crate::state::{save_config, ActiveJob, AppState, JobQueue, SavedConfig};

static NEXT_JOB_SEQ: AtomicU64 = AtomicU64::new(1);

pub struct PersistentWorker {
    child: Child,
    stdin: ChildStdin,
    stdout: Lines<BufReader<ChildStdout>>,
    diagnostics: tokio::task::JoinHandle<String>,
}

impl Drop for PersistentWorker {
    fn drop(&mut self) {
        self.diagnostics.abort();
        let _ = self.child.start_kill();
    }
}

pub fn shutdown_persistent_worker(app: &AppHandle) {
    let worker = {
        let state = app.state::<AppState>();
        let mut guard = match state.persistent_worker.try_lock() {
            Ok(guard) => guard,
            Err(_) => return,
        };
        guard.take()
    };
    drop(worker);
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
    json!({"config": cfg, "scope": scope, "action": action, "body": body, "source_root": source})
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
            if let Some(record) = records.iter_mut().find(|record| record.id == event["id"] && record.repository == event["repository"]) {
                let mut value = serde_json::to_value(&*record).map_err(|error| error.to_string())?;
                for field in ["local", "latest", "asset", "update", "selected_tag", "selected_asset", "preferred_asset", "installed_id", "installed_name", "installed_version", "installed_dir", "installed_auto_disabled"] {
                    if let Some(update) = event["value"].get(field) {
                        value[field] = update.clone();
                    }
                }
                *record = serde_json::from_value(value).map_err(|error| error.to_string())?;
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

async fn handle_worker_event(app: &AppHandle, event: &Value, job_id: Option<&str>) -> Result<(), String> {
    let state = app.state::<AppState>();
    if matches!(event["type"].as_str(), Some("record" | "project" | "download" | "done")) {
        let mut cfg = state.config.lock().map_err(|error| error.to_string())?;
        apply_event(&mut cfg, event)?;
        save_config(&cfg);
    }
    if matches!(event["type"].as_str(), Some("progress" | "check_finished" | "transfer")) {
        if let Some(id) = job_id {
            let mut jobs = state.job.lock().map_err(|error| error.to_string())?;
            if let Some(job) = jobs.get_mut(id).filter(|job| !job.done) {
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

async fn run(app: &AppHandle, request: Value, job_id: Option<&str>) -> Result<Value, String> {
    let mut child = tokio::process::Command::new(worker_path(app)?)
        .kill_on_drop(true)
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
    let (cancel_flag, cancel_notify) = if let Some(id) = job_id {
        let state = app.state::<AppState>();
        let jobs = state.job.lock().map_err(|error| error.to_string())?;
        jobs.get(id)
            .map(|job| (Some(job.cancelled.clone()), Some(job.cancel_notify.clone())))
            .unwrap_or((None, None))
    } else {
        (None, None)
    };
    let mut result = None;
    let mut cancel_sent = false;
    let mut cancel_deadline: Option<tokio::time::Instant> = None;

    if cancel_flag.as_ref().is_some_and(|flag| flag.load(Ordering::SeqCst)) {
        let _ = input.write_all(b"cancel\n").await;
        cancel_sent = true;
        cancel_deadline = Some(tokio::time::Instant::now() + Duration::from_secs(5));
    }

    loop {
        let notify = cancel_notify.as_ref();
        tokio::select! {
            line = lines.next_line() => {
                let line = match line {
                    Ok(Some(line)) => line,
                    Ok(None) => break,
                    Err(error) => {
                        diagnostics.abort();
                        let _ = child.kill().await;
                        let _ = child.wait().await;
                        return Err(error.to_string());
                    }
                };
                if line.trim().is_empty() {
                    continue;
                }
                let Ok(event) = serde_json::from_str::<Value>(&line) else {
                    continue;
                };
                if let Err(error) = handle_worker_event(app, &event, job_id).await {
                    diagnostics.abort();
                    let _ = child.kill().await;
                    let _ = child.wait().await;
                    return Err(error);
                }
                if event["type"] == "done" {
                    result = Some(if let Some(error) = event["error"].as_str() { Err(error.into()) } else { Ok(event["result"].clone()) });
                    break;
                }
            }
            _ = async {
                if let Some(n) = notify {
                    n.notified().await;
                } else {
                    std::future::pending::<()>().await;
                }
            }, if !cancel_sent && notify.is_some() => {
                if cancel_flag.as_ref().is_some_and(|flag| flag.load(Ordering::SeqCst)) {
                    let _ = input.write_all(b"cancel\n").await;
                    let _ = input.flush().await;
                    cancel_sent = true;
                    cancel_deadline = Some(tokio::time::Instant::now() + Duration::from_secs(5));
                }
            }
            _ = async {
                if let Some(deadline) = cancel_deadline {
                    tokio::time::sleep_until(deadline).await;
                } else {
                    std::future::pending::<()>().await;
                }
            }, if cancel_sent && cancel_deadline.is_some() => {
                let _ = child.kill().await;
                if result.is_none() {
                    result = Some(Err("任务已取消。".into()));
                }
                break;
            }
        }
    }
    drop(input);
    let status = child.wait().await.map_err(|error| error.to_string())?;
    let diagnostic = diagnostics.await.unwrap_or_default();
    if let Some(outcome) = result {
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
        handle_worker_event(app, &event, None).await?;
        if event["type"] == "done" {
            return if let Some(error) = event["error"].as_str() {
                Err(error.into())
            } else {
                Ok(event["result"].clone())
            };
        }
    }
}

pub async fn call(app: &AppHandle, request: Value) -> Result<Value, String> {
    let state = app.state::<AppState>();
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
                if worker_dead && attempt == 0 {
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
    let is_check = request["action"].as_str() == Some("check");
    if jobs.has_unfinished() {
        if !is_check {
            return Err("已有任务正在执行，请等待完成或取消。".into());
        }
        jobs.items.push_back(ActiveJob {
            id: identity,
            done: false,
            queued: true,
            error: String::new(),
            progress: 0,
            transfer: None,
            lines: vec!["已加入检查队列，等待当前任务完成…".into()],
            checked_ids: Vec::new(),
            cancelled: Arc::new(AtomicBool::new(false)),
            cancel_notify: Arc::new(Notify::new()),
            request: Some(request),
        });
        return Ok(None);
    }
    jobs.items.push_back(ActiveJob {
        id: identity,
        done: false,
        queued: false,
        error: String::new(),
        progress: 0,
        transfer: None,
        lines: vec!["任务已开始。".into()],
        checked_ids: Vec::new(),
        cancelled: Arc::new(AtomicBool::new(false)),
        cancel_notify: Arc::new(Notify::new()),
        request: None,
    });
    Ok(Some(request))
}

pub(crate) fn finish_and_take_next(jobs: &mut JobQueue, identity: &str, result: Result<(), String>) -> Option<(String, Value)> {
    if let Some(job) = jobs.get_mut(identity) {
        job.done = true;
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
    worker_path(&app)?;
    let seq = NEXT_JOB_SEQ.fetch_add(1, Ordering::Relaxed);
    let identity = format!("{}-{seq}", chrono::Utc::now().timestamp_nanos_opt().unwrap_or(0));
    let immediate = {
        let state = app.state::<AppState>();
        let mut jobs = state.job.lock().map_err(|error| error.to_string())?;
        enqueue_job(&mut jobs, identity.clone(), request)?
    };
    let queued = immediate.is_none();
    let response = json!({"job_id": identity, "queued": queued});
    let Some(mut current_request) = immediate else { return Ok(response); };
    let mut current_id = identity;
    tauri::async_runtime::spawn(async move {
        loop {
            let outcome = run(&app, current_request, Some(&current_id)).await.map(|_| ());
            let state = app.state::<AppState>();
            let next = state.job.lock().ok().and_then(|mut jobs| finish_and_take_next(&mut jobs, &current_id, outcome));
            let Some((next_id, mut next_request)) = next else { break };
            if let Ok(cfg) = state.config.lock() {
                if let Ok(cfg_value) = serde_json::to_value(&*cfg) {
                    next_request["config"] = cfg_value;
                }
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
        let loaded = crate::state::load_config_from(&cfg_file);
        assert!(loaded.portable.is_empty());
        let has_backup = std::fs::read_dir(&dir)
            .unwrap()
            .filter_map(|e| e.ok())
            .any(|e| e.file_name().to_string_lossy().starts_with("tauri_state.json.corrupt."));
        assert!(has_backup);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
