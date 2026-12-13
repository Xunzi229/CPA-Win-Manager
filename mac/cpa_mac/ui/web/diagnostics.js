function failureKind(message) {
  const category = /^\[(取消|网络|文件|权限|超时|校验|系统|操作)\]/.exec(message);
  if (category) return category[1];
  if (/已取消/.test(message)) return "取消";
  if (/超时|timed out/i.test(message)) return "超时";
  if (/权限|permission denied/i.test(message)) return "权限";
  if (/配置失败|保存失败|写入失败|文件不存在/.test(message)) return "文件";
  if (/网络|代理|HTTP|连接/.test(message)) return "网络";
  if (/校验|SHA256|无效/.test(message)) return "校验";
  return "操作";
}

function reportFailure(source, error, notify = true) {
  const message = error?.message || String(error);
  const kind = failureKind(message);
  const cancelled = kind === "取消";
  const detail = message.replace(/^\[.+?\] /, "");
  const text = source + "：" + detail;
  logLine(`[${kind}] ${text}`, cancelled ? "信息" : "错误");
  if (notify && !cancelled) showToast(text, "error", null, false);
}

function logLine(msg, level = "信息") {
  const logEl = document.getElementById("log");
  if (!logEl) return;
  const time = new Date().toTimeString().split(" ")[0];
  const entry = time + " [" + level + "] " + msg;
  const current = logEl.textContent ? logEl.textContent.split("\n") : [];
  current.push(entry);
  if (current.length > MAX_LOG_LINES) {
    current.splice(0, current.length - MAX_LOG_LINES);
  }
  logEl.textContent = current.join("\n");
  logEl.scrollTop = logEl.scrollHeight;
}

function clearLog() {
  const logEl = document.getElementById("log");
  if (logEl) logEl.textContent = "";
}
