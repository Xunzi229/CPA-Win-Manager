const pendingEdits = new Set();

function invokeNative(command, args = {}) {
  const operation = sendNative(command, args);
  if ((command === "project_action" || command === "software_action")
      && ["edit", "add", "remove", "directory", "select_release", "toggle_pin", "save_key",
          "reset_key", "bind_installed", "unbind_installed"].includes(args.action)) {
    pendingEdits.add(operation);
    const remove = () => pendingEdits.delete(operation);
    operation.then(remove, remove);
  }
  return operation;
}

async function sendNative(command, args) {
  try {
    const result = await window.__TAURI__.core.invoke(command, args);
    if (command !== "get_job" && result && result.error) throw new Error(result.error);
    return result;
  } catch (error) {
    throw new Error(error.message || String(error));
  }
}

async function api(path, body) {
  if (usesNativeBridge) {
    if (path === "/api/state") {
      return await invokeNative("get_state");
    }
    if (path.startsWith("/api/job/")) {
      return await invokeNative("get_job", {jobId: path.split("/")[3]});
    }
    const cmdMap = {
      "/api/settings": "save_settings",
      "/api/cancel": "cancel_job",
      "/api/choose-directory": "choose_directory",
      "/api/open": "open_path",
      "/api/macos/doctor": "macos_doctor",
      "/api/installed-apps": "scan_installed_apps",
      "/api/catalog": "get_catalog",
      "/api/manager/check-update": "check_manager_update"
    };
    if (cmdMap[path]) {
      return await invokeNative(cmdMap[path], body || {});
    }
    if (path.startsWith("/api/project/")) {
      const parts = path.split("/");
      const result = await invokeNative("project_action", {
        key: parts[3],
        action: parts[4].replaceAll("-", "_"),
        body: body || {}
      });
      if (parts[4] === "read-key" || parts[4] === "save-key" || parts[4] === "reset-key") return result;
      return result.job_id ? result : {...await api("/api/state"), ...result};
    }
    if (path.startsWith("/api/software/")) {
      const parts = path.split("/");
      const result = await invokeNative("software_action", {
        mode: parts[3],
        action: parts[4].replaceAll("-", "_"),
        body: body || {}
      });
      if (parts[4] === "release-options" || parts[4] === "release-assets") return result;
      return result.job_id ? result : {...await api("/api/state"), ...result};
    }
    throw new Error("原生应用不支持此接口：" + path);
  }

  const response = await fetch(path, {
    method: path === "/api/state" || path.startsWith("/api/job/") ? "GET" : "POST",
    headers: {"Content-Type": "application/json"},
    body: path === "/api/state" || path.startsWith("/api/job/") ? undefined : JSON.stringify(body || {})
  });
  const data = await response.json();
  if (!response.ok || data.error) throw new Error(data.error || "操作失败");
  return data;
}
