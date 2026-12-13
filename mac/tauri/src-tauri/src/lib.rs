use tauri::Manager;
mod lifecycle;
mod commands;
mod github_search;
mod installed_apps;
mod native_tasks;
mod state;

pub fn run() {
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .setup(|app| {
            use tauri_plugin_dialog::DialogExt;
            match state::AppState::load() {
                Ok(state) => { app.manage(state); }
                Err(error) => {
                    eprintln!("[配置] {error}");
                    if let Some(window) = app.get_webview_window("main") { let _ = window.hide(); }
                    let handle = app.handle().clone();
                    app.dialog().message(error).title("无法加载配置").show(move |_| handle.exit(1));
                }
            }
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            commands::get_state,
            commands::save_settings,
            commands::choose_directory,
            commands::open_path,
            commands::project_action,
            commands::open_project_page,
            commands::copy_text,
            commands::software_action,
            commands::get_job,
            commands::cancel_job,
            commands::pause_job,
            commands::install_manager_update,
            lifecycle::finish_close,
            commands::macos_doctor,
            commands::scan_installed_apps,
            commands::get_catalog,
            commands::check_manager_update
        ])
        .build(tauri::generate_context!())
        .expect("error while building tauri application");

    app.run(|app_handle, event| {
        let Some(state) = app_handle.try_state::<state::AppState>() else { return };
        match event {
            tauri::RunEvent::WindowEvent { label, event: tauri::WindowEvent::CloseRequested { api, .. }, .. }
                if label == "main" && !state.lifecycle.approved() => {
                    api.prevent_close();
                    lifecycle::request_close(app_handle);
                }
            tauri::RunEvent::ExitRequested { api, .. }
                if !state.lifecycle.approved() => {
                    api.prevent_exit();
                    lifecycle::request_close(app_handle);
                }
            _ => {}
        }
    });
}
