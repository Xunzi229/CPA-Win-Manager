use std::collections::{HashMap, VecDeque};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;
use serde::{Deserialize, Serialize};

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
    pub request: Option<serde_json::Value>,
}

impl ActiveJob {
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
            if job.queued {
                job.done = true;
                job.queued = false;
                job.request = None;
                job.error = "排队检查已取消。".to_string();
                job.lines.push("排队检查已取消。".to_string());
            } else {
                job.lines.push("正在取消任务，请等待当前文件操作安全结束。".to_string());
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
    pub cache: Mutex<HashMap<String, (Instant, serde_json::Value)>>,
}

impl Default for AppState {
    fn default() -> Self {
        let config = load_config();
        Self {
            config: Mutex::new(config),
            job: Mutex::new(JobQueue::default()),
            cache: Mutex::new(HashMap::new()),
        }
    }
}

pub fn config_path() -> PathBuf {
    let base = dirs::data_dir()
        .or_else(dirs::home_dir)
        .unwrap_or_else(|| PathBuf::from("/tmp"));
    base.join("CPA-Unified-Manager").join("tauri_state.json")
}

pub fn load_config() -> SavedConfig {
    let path = config_path();
    if let Ok(content) = std::fs::read_to_string(&path) {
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
                save_config(&cfg);
            }
            return cfg;
        }
    }
    let default_cfg = SavedConfig::default();
    save_config(&default_cfg);
    default_cfg
}

pub fn save_config(cfg: &SavedConfig) {
    let path = config_path();
    if let Some(parent) = path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    if let Ok(json) = serde_json::to_string_pretty(cfg) {
        let _ = std::fs::write(path, json);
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
