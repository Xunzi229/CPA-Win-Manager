use std::collections::{HashMap, VecDeque};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;
use serde::{Deserialize, Serialize};
use tokio::sync::Notify;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ProjectInfo {
    pub key: String,
    pub title: String,
    pub repo: String,
    pub binary: String,
    pub config: String,
    pub directory: String,
    pub latest: String,
    pub asset: String,
    pub local: String,
    pub update: bool,
    pub installed: bool,
    pub service: String,
    pub is_running: bool,
    pub endpoint: String,
    pub admin_key: String,
    pub admin_key_note: String,
    pub backup_count: u64,
    #[serde(default)]
    pub brew_missing: bool,
    #[serde(default)]
    pub port_info: Option<serde_json::Value>,
    #[serde(default)]
    pub last_check: f64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct SoftwareRecord {
    pub id: String,
    pub name: String,
    pub repository: String,
    pub directory: String,
    pub preserve: String,
    pub latest: String,
    pub asset: String,
    pub local: String,
    pub update: bool,
    #[serde(default)]
    pub selected_tag: String,
    #[serde(default)]
    pub selected_asset: String,
    #[serde(default)]
    pub preferred_asset: String,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub prerelease_once: bool,
    #[serde(skip)]
    pub regular_release: Option<Box<SoftwareRecord>>,
    #[serde(default)]
    pub installed_id: String,
    #[serde(default)]
    pub installed_name: String,
    #[serde(default)]
    pub installed_version: String,
    #[serde(default)]
    pub installed_dir: String,
    #[serde(default)]
    pub installed_auto_disabled: bool,
    #[serde(default)]
    pub pinned: bool,
}

impl SoftwareRecord {
    pub fn restore_regular_release(&mut self) {
        if let Some(regular) = self.regular_release.take() {
            self.latest = regular.latest;
            self.asset = regular.asset;
            self.update = regular.update;
            self.selected_tag = regular.selected_tag;
            self.selected_asset = regular.selected_asset;
            self.preferred_asset = regular.preferred_asset;
        }
        self.prerelease_once = false;
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CatalogItem {
    pub mode: String,
    pub name: String,
    pub description: String,
    pub repository: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RowTransfer {
    pub id: String,
    pub mode: String,
    pub received: u64,
    pub total: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct JobSnapshot {
    pub id: String,
    pub done: bool,
    pub error: String,
    pub progress: u32,
    pub transfer: Option<RowTransfer>,
    pub lines: Vec<String>,
    pub line_offset: usize,
    pub checked_ids: Vec<String>,
    #[serde(default)]
    pub queued: bool,
    pub page: String,
    pub paused: bool,
    pub committing: bool,
    pub cancelling: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct FullState {
    pub version: String,
    pub proxy_enabled: bool,
    pub proxy: String,
    pub github_mirror: String,
    pub mirror_use_proxy: bool,
    pub proxy_label: String,
    pub download_directory: String,
    pub download_workers: u32,
    pub prerelease: bool,
    pub visible_tabs: Vec<String>,
    pub tab_order: Vec<String>,
    pub projects: HashMap<String, ProjectInfo>,
    pub portable: Vec<SoftwareRecord>,
    pub packages: Vec<SoftwareRecord>,
    pub apps_directory: String,
    pub catalog: Vec<CatalogItem>,
    pub categories: Vec<String>,
    pub manager_last_check: f64,
    pub job: Option<JobSnapshot>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct SavedConfig {
    #[serde(skip)]
    pub generation: u64,
    pub proxy_enabled: bool,
    pub proxy: String,
    #[serde(default)]
    pub github_mirror: String,
    #[serde(default)]
    pub mirror_use_proxy: bool,
    pub download_directory: String,
    pub download_workers: u32,
    pub prerelease: bool,
    #[serde(default = "default_visible_tabs")]
    pub visible_tabs: Vec<String>,
    #[serde(default = "default_tab_order")]
    pub tab_order: Vec<String>,
    pub cli_directory: String,
    pub plus_directory: String,
    pub portable: Vec<SoftwareRecord>,
    pub packages: Vec<SoftwareRecord>,
    #[serde(default)]
    pub manager_last_check: f64,
    #[serde(default)]
    pub manager_release: Option<serde_json::Value>,
    #[serde(default)]
    pub project_status: HashMap<String, serde_json::Value>,
    #[serde(default)]
    pub downloaded_files: Vec<serde_json::Value>,
}

impl SavedConfig {
    pub fn restore_regular_releases(&mut self) {
        for record in self.portable.iter_mut().chain(self.packages.iter_mut()) {
            record.restore_regular_release();
        }
    }
}

const TAB_KEYS: [&str; 4] = ["portable", "package", "cli", "plus"];

fn default_visible_tabs() -> Vec<String> {
    ["portable", "package"].into_iter().map(String::from).collect()
}

fn default_tab_order() -> Vec<String> {
    TAB_KEYS.into_iter().map(String::from).collect()
}

pub fn normalize_tab_order(tabs: &[String]) -> Vec<String> {
    let mut order = Vec::new();
    for key in tabs.iter().cloned().chain(default_tab_order()) {
        if TAB_KEYS.contains(&key.as_str()) && !order.contains(&key) {
            order.push(key);
        }
    }
    order
}

pub fn normalize_visible_tabs(tabs: &[String], order: &[String]) -> Vec<String> {
    order.iter().filter(|key| tabs.contains(*key)).cloned().collect()
}

impl Default for SavedConfig {
    fn default() -> Self {
        let home = dirs::home_dir().unwrap_or_else(|| PathBuf::from("/Users/Shared"));
        let apps = home.join("Applications");
        let downloads = home.join("Downloads");
        Self {
            generation: 0,
            proxy_enabled: false,
            proxy: "http://127.0.0.1:7890".to_string(),
            github_mirror: String::new(),
            mirror_use_proxy: false,
            download_directory: downloads.to_string_lossy().to_string(),
            download_workers: 4,
            prerelease: false,
            visible_tabs: default_visible_tabs(),
            tab_order: default_tab_order(),
            cli_directory: apps.join("CLIProxyAPI").to_string_lossy().to_string(),
            plus_directory: apps.join("CPA-Manager-Plus").to_string_lossy().to_string(),
            portable: Vec::new(),
            packages: Vec::new(),
            manager_last_check: 0.0,
            manager_release: None,
            project_status: HashMap::new(),
            downloaded_files: Vec::new(),
        }
    }
}

pub const MAX_JOB_LINES: usize = 2000;

pub struct ActiveJob {
    pub id: String,
    pub done: bool,
    pub queued: bool,
    pub error: String,
    pub progress: u32,
    pub transfer: Option<RowTransfer>,
    pub lines: Vec<String>,
    pub line_offset: usize,
    pub checked_ids: Vec<String>,
    pub cancelled: Arc<AtomicBool>,
    pub control_changed: Arc<Notify>,
    pub page: String,
    pub paused: bool,
    pub committing: bool,
    pub request: Option<serde_json::Value>,
}

impl ActiveJob {
    pub fn push_line(&mut self, line: String) {
        self.lines.push(line);
        if self.lines.len() > MAX_JOB_LINES {
            let excess = self.lines.len() - MAX_JOB_LINES;
            self.lines.drain(..excess);
            self.line_offset += excess;
        }
    }

    pub fn snapshot(&self) -> JobSnapshot {
        JobSnapshot {
            id: self.id.clone(),
            done: self.done,
            error: self.error.clone(),
            progress: self.progress,
            transfer: self.transfer.clone(),
            lines: self.lines.clone(),
            line_offset: self.line_offset,
            checked_ids: self.checked_ids.clone(),
            queued: self.queued,
            page: self.page.clone(),
            paused: self.paused,
            committing: self.committing,
            cancelling: self.cancelled.load(Ordering::SeqCst),
        }
    }
}

#[derive(Default)]
pub struct JobQueue {
    pub stopping: bool,
    pub items: VecDeque<ActiveJob>,
}

impl JobQueue {
    pub fn has_unfinished(&self) -> bool {
        self.items.iter().any(|job| !job.done)
    }

    pub fn current_snapshot(&self) -> Option<JobSnapshot> {
        self.items.iter().find(|job| !job.done && !job.queued)
            .or_else(|| self.items.iter().find(|job| !job.done))
            .or_else(|| self.items.back())
            .map(ActiveJob::snapshot)
    }

    pub fn get(&self, id: &str) -> Option<&ActiveJob> {
        self.items.iter().find(|job| job.id == id)
    }

    pub fn get_mut(&mut self, id: &str) -> Option<&mut ActiveJob> {
        self.items.iter_mut().find(|job| job.id == id)
    }

    pub fn set_paused(&mut self, id: &str, paused: bool) -> Result<(), String> {
        let job = self.get_mut(id).ok_or("任务不存在。")?;
        if job.done || job.queued || job.committing || job.cancelled.load(Ordering::SeqCst)
            || (paused && job.transfer.is_none()) {
            return Err("当前任务不支持暂停。".into());
        }
        job.paused = paused;
        job.control_changed.notify_one();
        Ok(())
    }

    pub fn cancel_all(&mut self) { self.cancel(None); }

    pub fn cancel(&mut self, id: Option<&str>) {
        for job in self.items.iter_mut().filter(|job| !job.done && id.is_none_or(|id| id == job.id)) {
            if job.cancelled.swap(true, Ordering::SeqCst) { continue; }
            job.paused = false;
            job.control_changed.notify_one();
            if job.queued {
                job.done = true;
                job.queued = false;
                job.request = None;
                job.error = "排队检查已取消。".to_string();
                job.push_line("排队检查已取消。".to_string());
            } else {
                job.push_line("正在取消任务，请等待当前文件操作安全结束。".to_string());
            }
        }
    }

    pub fn prune_finished(&mut self) {
        while self.items.iter().filter(|job| job.done).count() > 64 {
            let Some(pos) = self.items.iter().position(|job| job.done) else { break };
            self.items.remove(pos);
        }
    }
}

pub struct AppState {
    pub lifecycle: crate::lifecycle::Lifecycle,
    pub config: Mutex<SavedConfig>,
    pub job: Mutex<JobQueue>,
    pub file_operation: Arc<tokio::sync::Mutex<()>>,
    pub installed_apps_cache: Mutex<Option<(Instant, Vec<crate::installed_apps::InstalledApp>)>>,
    pub persistent_worker: tokio::sync::Mutex<Option<crate::native_tasks::PersistentWorker>>,
}

impl AppState {
    pub fn load() -> Result<Self, String> {
        let config = load_config_from(&config_path())?;
        Ok(Self {
            lifecycle: Default::default(),
            config: Mutex::new(config),
            job: Mutex::new(JobQueue::default()),
            file_operation: Default::default(),
            installed_apps_cache: Mutex::new(None),
            persistent_worker: tokio::sync::Mutex::new(None),
        })
    }
}

pub fn config_path() -> PathBuf {
    let base = dirs::data_dir()
        .or_else(dirs::home_dir)
        .unwrap_or_else(|| PathBuf::from("/tmp"));
    base.join("CPA-Unified-Manager").join("tauri_state.json")
}

static CONFIG_TMP_SEQ: AtomicU64 = AtomicU64::new(1);

pub fn load_config_from(path: &std::path::Path) -> Result<SavedConfig, String> {
    let content = match std::fs::read_to_string(path) {
        Ok(content) => Some(content),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => None,
        Err(error) => return Err(format!("读取配置失败：{error}")),
    };
    if let Some(content) = content {
        if let Ok(mut cfg) = serde_json::from_str::<SavedConfig>(&content) {
            cfg.tab_order = normalize_tab_order(&cfg.tab_order);
            cfg.visible_tabs = normalize_visible_tabs(&cfg.visible_tabs, &cfg.tab_order);
            if cfg.visible_tabs.is_empty() {
                cfg.visible_tabs = normalize_visible_tabs(&default_visible_tabs(), &cfg.tab_order);
            }
            let mut changed = false;
            for record in &mut cfg.packages {
                if record.name == "releases" || record.name.is_empty() {
                    let clean = record.repository.trim_end_matches('/').trim_end_matches(".git");
                    if let Some(project) = clean.rsplit('/').next() {
                        if !project.is_empty() && project != "releases" {
                            record.name = project.to_string();
                            changed = true;
                        }
                    }
                }
            }
            if changed {
                save_config_to(path, &cfg)?;
            }
            return Ok(cfg);
        }
        let ts = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let backup = path.with_file_name(format!("tauri_state.json.corrupt.{ts}"));
        std::fs::rename(path, &backup).map_err(|error| format!("备份损坏配置失败：{error}"))?;
        eprintln!("损坏配置已备份到 {}", backup.display());
    }
    let cfg = SavedConfig::default();
    save_config_to(path, &cfg)?;
    Ok(cfg)
}

pub fn commit_config(current: &mut SavedConfig, draft: SavedConfig) -> Result<(), String> {
    commit_to(&config_path(), current, draft)
}

fn commit_to(path: &std::path::Path, current: &mut SavedConfig, draft: SavedConfig) -> Result<(), String> {
    if *current != draft {
        save_config_to(path, &draft)?;
        *current = draft;
    }
    Ok(())
}

fn save_config_to(path: &std::path::Path, cfg: &SavedConfig) -> Result<(), String> {
    use std::io::Write;
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).map_err(|err| format!("创建配置目录失败：{err}"))?;
    }
    // 界面和安装任务使用临时版本，写盘时只还原版本选择，保留仓库迁移和本地版本。
    let mut saved = cfg.clone();
    saved.restore_regular_releases();
    let json = serde_json::to_vec_pretty(&saved).map_err(|err| format!("序列化配置失败：{err}"))?;
    let mut options = std::fs::OpenOptions::new();
    options.write(true).create_new(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600);
    }
    let (tmp, mut file) = loop {
        let seq = CONFIG_TMP_SEQ.fetch_add(1, Ordering::Relaxed);
        let tmp = path.with_file_name(format!(".tauri_state.{}.{seq}.tmp", std::process::id()));
        match options.open(&tmp) {
            Ok(file) => break (tmp, file),
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(error) => return Err(format!("写入配置失败：{error}")),
        }
    };
    let write_res = (|| -> std::io::Result<()> {
        file.write_all(&json)?;
        file.sync_all()?;
        drop(file);
        std::fs::rename(&tmp, path)?;
        Ok(())
    })();
    if let Err(err) = write_res {
        let _ = std::fs::remove_file(&tmp);
        return Err(format!("写入配置失败：{err}"));
    }
    Ok(())
}

#[cfg(test)]
mod config_tests {
    use super::*;

    #[test]
    fn config_save_preserves_existing_temporary_files() {
        let dir = std::env::temp_dir().join(format!("cpa-collision-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let seq = CONFIG_TMP_SEQ.load(Ordering::Relaxed);
        let existing = dir.join(format!(".tauri_state.{}.{seq}.tmp", std::process::id()));
        std::fs::write(&existing, "preserve").unwrap();
        let path = dir.join("settings.json");
        save_config_to(&path, &SavedConfig::default()).unwrap();
        assert_eq!(std::fs::read_to_string(existing).unwrap(), "preserve");
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            assert_eq!(std::fs::metadata(&path).unwrap().permissions().mode() & 0o777, 0o600);
        }
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn failed_commit_preserves_memory_and_disk() {
        let dir = std::env::temp_dir().join(format!("cpa-txn-{}", std::process::id()));
        let file = dir.join("settings.json");
        let mut current = load_config_from(&file).unwrap();
        let mut draft = current.clone();
        draft.download_workers = 12;
        draft.tab_order.swap(0, 1);
        draft.visible_tabs.swap(0, 1);
        assert!(commit_to(&file.join("invalid"), &mut current, draft.clone()).is_err());
        assert_eq!(current, load_config_from(&file).unwrap());
        assert_ne!(current, draft);
        commit_to(&file, &mut current, draft.clone()).unwrap();
        assert_eq!(load_config_from(&file).unwrap(), draft);
        assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 1);
        std::fs::remove_dir_all(dir).unwrap();
    }
}

pub fn expand_tilde(path: &str) -> PathBuf {
    if let Some(stripped) = path.strip_prefix("~/") {
        if let Some(home) = dirs::home_dir() {
            return home.join(stripped);
        }
    }
    PathBuf::from(path)
}
