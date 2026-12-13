use std::sync::Arc;
use std::sync::atomic::{AtomicU8, Ordering};
use tauri::{AppHandle, Manager};
use tokio::sync::{OwnedRwLockReadGuard, OwnedRwLockWriteGuard, RwLock};
use crate::state::AppState;

const RUNNING: u8 = 0;
const SAVING: u8 = 1;
const DRAINING: u8 = 2;
const APPROVED: u8 = 3;

#[derive(Default)]
pub struct Lifecycle {
    phase: AtomicU8,
    work: Arc<RwLock<()>>,
}

impl Lifecycle {
    pub fn enter(&self) -> Result<OwnedRwLockReadGuard<()>, String> {
        let guard = self.work.clone().try_read_owned().map_err(|_| "正在更新管理器或退出。")?;
        if self.phase.load(Ordering::SeqCst) >= DRAINING {
            return Err("管理器正在退出。".into());
        }
        Ok(guard)
    }

    pub fn exclusive(&self) -> Result<OwnedRwLockWriteGuard<()>, String> {
        let guard = self.work.clone().try_write_owned().map_err(|_| "请等待当前操作结束后再更新管理器。")?;
        if self.phase.load(Ordering::SeqCst) != RUNNING {
            return Err("管理器正在退出。".into());
        }
        Ok(guard)
    }

    pub fn approved(&self) -> bool { self.phase.load(Ordering::SeqCst) == APPROVED }

    fn transition(&self, from: u8, to: u8) -> bool {
        self.phase.compare_exchange(from, to, Ordering::SeqCst, Ordering::SeqCst).is_ok()
    }
}

pub fn request_close(app: &AppHandle) {
    let state = app.state::<AppState>();
    if !state.lifecycle.transition(RUNNING, SAVING) { return; }
    if let Some(window) = app.get_webview_window("main") {
        if window.eval("window.prepareManagerClose ? window.prepareManagerClose() : window.__TAURI__.core.invoke('finish_close', {saved:true})").is_ok() {
            return;
        }
    }
    finish_close(app.clone(), true);
}

#[tauri::command]
pub fn finish_close(app: AppHandle, saved: bool) {
    let state = app.state::<AppState>();
    if !saved {
        state.lifecycle.transition(SAVING, RUNNING);
        return;
    }
    if !state.lifecycle.transition(SAVING, DRAINING) { return; }
    {
        let mut jobs = state.job.lock().unwrap_or_else(|error| error.into_inner());
        jobs.stopping = true;
        jobs.cancel_all();
    }
    tauri::async_runtime::spawn(async move {
        let state = app.state::<AppState>();
        let _idle = state.lifecycle.work.write().await;
        crate::native_tasks::shutdown_persistent_worker(&app).await;
        if state.lifecycle.transition(DRAINING, APPROVED) {
            app.exit(0);
        }
    });
}

pub async fn restart_ready(app: &AppHandle) {
    crate::native_tasks::shutdown_persistent_worker(app).await;
    app.state::<AppState>().lifecycle.phase.store(APPROVED, Ordering::SeqCst);
    app.exit(0);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn shutdown_is_idempotent_and_waits_for_writers() {
        let lifecycle = Lifecycle::default();
        let task = lifecycle.enter().unwrap();
        assert!(lifecycle.exclusive().is_err());
        assert!(lifecycle.transition(RUNNING, SAVING));
        assert!(!lifecycle.transition(RUNNING, SAVING));
        assert!(lifecycle.transition(SAVING, RUNNING));
        assert!(lifecycle.transition(RUNNING, SAVING));
        assert!(lifecycle.transition(SAVING, DRAINING));
        assert!(lifecycle.enter().is_err());
        assert!(lifecycle.work.try_write().is_err());
        drop(task);
        let _idle = lifecycle.work.write().await;
        assert!(lifecycle.transition(DRAINING, APPROVED));
        assert!(lifecycle.approved());
    }
}
