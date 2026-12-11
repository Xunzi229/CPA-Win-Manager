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
    pub checked_ids: Vec<String>,
    #[serde(default)]
    pub queued: bool,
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
    pub projects: HashMap<String, ProjectInfo>,
    pub portable: Vec<SoftwareRecord>,
    pub packages: Vec<SoftwareRecord>,
    pub apps_directory: String,
    pub catalog: Vec<CatalogItem>,
    pub categories: Vec<String>,
    pub manager_last_check: f64,
    pub job: Option<JobSnapshot>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SavedConfig {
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

pub const TAB_KEYS: [&str; 4] = ["cli", "plus", "portable", "package"];

pub fn default_visible_tabs() -> Vec<String> {
    ["cli", "plus", "package"].into_iter().map(String::from).collect()
}

pub fn normalize_visible_tabs(tabs: &[String]) -> Vec<String> {
    TAB_KEYS.iter().filter(|key| tabs.iter().any(|tab| tab == *key)).map(|key| key.to_string()).collect()
}

impl Default for SavedConfig {
    fn default() -> Self {
        let home = dirs::home_dir().unwrap_or_else(|| PathBuf::from("/Users/Shared"));
        let apps = home.join("Applications");
        let downloads = home.join("Downloads");
        Self {
            proxy_enabled: false,
            proxy: "http://127.0.0.1:7890".to_string(),
            github_mirror: String::new(),
            mirror_use_proxy: false,
            download_directory: downloads.to_string_lossy().to_string(),
            download_workers: 4,
            prerelease: false,
            visible_tabs: default_visible_tabs(),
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
    pub checked_ids: Vec<String>,
    pub cancelled: Arc<AtomicBool>,
    pub cancel_notify: Arc<Notify>,
    pub request: Option<serde_json::Value>,
}

impl ActiveJob {
    pub fn push_line(&mut self, line: String) {
        self.lines.push(line);
        if self.lines.len() > MAX_JOB_LINES {
            let excess = self.lines.len() - MAX_JOB_LINES;
            self.lines.drain(..excess);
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
            checked_ids: self.checked_ids.clone(),
            queued: self.queued,
        }
    }
}

#[derive(Default)]
pub struct JobQueue {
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

    pub fn cancel_all(&mut self) {
        for job in self.items.iter_mut().filter(|job| !job.done) {
            job.cancelled.store(true, Ordering::SeqCst);
            job.cancel_notify.notify_waiters();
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
    pub config: Mutex<SavedConfig>,
    pub job: Mutex<JobQueue>,
    pub installed_apps_cache: Mutex<Option<(Instant, Vec<crate::installed_apps::InstalledApp>)>>,
    pub persistent_worker: tokio::sync::Mutex<Option<crate::native_tasks::PersistentWorker>>,
}

impl Default for AppState {
    fn default() -> Self {
        let config = load_config();
        Self {
            config: Mutex::new(config),
            job: Mutex::new(JobQueue::default()),
            installed_apps_cache: Mutex::new(None),
            persistent_worker: tokio::sync::Mutex::new(None),
        }
    }
}

pub fn config_path() -> PathBuf {
    let base = dirs::data_dir()
        .or_else(dirs::home_dir)
        .unwrap_or_else(|| PathBuf::from("/tmp"));
    base.join("CPA-Unified-Manager").join("tauri_state.json")
}

static CONFIG_TMP_SEQ: AtomicU64 = AtomicU64::new(1);

pub fn load_config_from(path: &std::path::Path) -> SavedConfig {
    if let Ok(content) = std::fs::read_to_string(path) {
        if let Ok(mut cfg) = serde_json::from_str::<SavedConfig>(&content) {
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
                save_config_to(path, &cfg);
            }
            return cfg;
        }
        let ts = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_secs())
            .unwrap_or(0);
        let backup = path.with_file_name(format!("tauri_state.json.corrupt.{ts}"));
        if let Err(err) = std::fs::rename(path, &backup) {
            eprintln!("备份损坏配置文件失败: {err}");
        }
    }
    let default_cfg = SavedConfig::default();
    save_config_to(path, &default_cfg);
    default_cfg
}

pub fn load_config() -> SavedConfig {
    load_config_from(&config_path())
}

pub fn save_config_to(path: &std::path::Path, cfg: &SavedConfig) {
    use std::io::Write;
    if let Some(parent) = path.parent() {
        if let Err(err) = std::fs::create_dir_all(parent) {
            eprintln!("创建配置目录失败: {err}");
            return;
        }
    }
    let json = match serde_json::to_string_pretty(cfg) {
        Ok(value) => value,
        Err(err) => {
            eprintln!("序列化配置失败: {err}");
            return;
        }
    };
    let seq = CONFIG_TMP_SEQ.fetch_add(1, Ordering::Relaxed);
    let tmp = path.with_file_name(format!(".tauri_state.{}.{seq}.tmp", std::process::id()));
    let write_res = (|| -> std::io::Result<()> {
        let mut file = std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&tmp)?;
        file.write_all(json.as_bytes())?;
        file.sync_all()?;
        drop(file);
        std::fs::rename(&tmp, path)?;
        Ok(())
    })();
    if let Err(err) = write_res {
        eprintln!("写入配置失败: {err}");
        let _ = std::fs::remove_file(&tmp);
    }
}

pub fn save_config(cfg: &SavedConfig) {
    save_config_to(&config_path(), cfg);
}

pub fn expand_tilde(path: &str) -> PathBuf {
    if let Some(stripped) = path.strip_prefix("~/") {
        if let Some(home) = dirs::home_dir() {
            return home.join(stripped);
        }
    }
    PathBuf::from(path)
}
