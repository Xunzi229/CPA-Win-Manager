const jobSnapshots = new Map();

function controlledJob(pause) {
  const jobs = [...jobSnapshots.values()].filter(job => !job.done && !job.committing && !job.cancelling
    && (!pause || (!job.queued && (job.paused || job.transfer))));
  return jobs.find(job => job.page === activeTab) || jobs.find(job => !job.queued) || jobs[0];
}

function syncTaskControls() {
  const pause = document.getElementById("pause");
  const target = controlledJob(true);
  pause.classList.toggle("hidden", !target);
  pause.textContent = target?.paused ? "继续" : "暂停";
  const cancel = document.getElementById("cancel");
  const job = controlledJob(false);
  cancel.classList.toggle("hidden", !job);
  cancel.title = job ? "取消 " + (job.page || "") + (job.queued ? " 排队任务" : " 当前任务") : "";
}

function bindTaskControls() {
  for (const action of ["pause", "cancel"]) {
    onBusyClick(document.getElementById(action), async () => {
      const job = controlledJob(action === "pause");
      if (!job) return;
      try {
        if (action === "pause") {
          await invokeNative("pause_job", {jobId: job.id, paused: !job.paused});
          job.paused = !job.paused;
        } else {
          await api("/api/cancel", {jobId: job.id});
          job.cancelling = true;
        }
        syncTaskControls();
      } catch (error) { reportFailure("任务控制失败", error); }
    });
  }
}

let activePollCount = 0;

let downloadMeterJob = null;

function updateDownloadMeter(jobId, transfer) {
  const container = document.getElementById("progress-container");
  if (!transfer || transfer.complete) {
    if (downloadMeterJob === jobId) {
      container.classList.add("hidden");
      downloadMeterJob = null;
    }
    return;
  }
  downloadMeterJob = jobId;
  const rows = transfer.mode === "portable" ? state?.portable : state?.packages;
  const row = transfer.mode === "project" ? state?.projects?.[transfer.id] : rows?.find(item => item.id === transfer.id);
  const name = transfer.mode === "manager" ? "管理器" : row?.asset || row?.name || row?.title || row?.directory || "";
  document.getElementById("download-title").textContent = name ? "正在下载 · " + name : "正在下载";
  const bar = document.getElementById("progress-bar");
  const amount = document.getElementById("progress-amount");
  const received = (transfer.received / 1048576).toFixed(2) + " MB";
  if (transfer.total > 0) {
    bar.value = Math.min(100, Math.floor(100 * transfer.received / transfer.total));
    amount.textContent = received + " / " + (transfer.total / 1048576).toFixed(2) + " MB · " + bar.value + "%";
  } else {
    bar.removeAttribute("value");
    amount.textContent = "已下载 " + received;
  }
  container.classList.remove("hidden");
}

async function poll(jobId, onBeforeRefresh = null, onProgress = null, actionType = "") {
  const statusEl = document.getElementById("status-text");
  const cancelBtn = document.getElementById("cancel");

  const hasRunningPoll = activePollCount > 0;
  activePollCount += 1;
  jobSnapshots.set(jobId, {id: jobId, page: activeTab});
  let counted = true;
  const releasePoll = () => {
    if (counted) {
      counted = false;
      jobSnapshots.delete(jobId);
      syncTaskControls();
      activePollCount = Math.max(0, activePollCount - 1);
    }
  };

  cancelBtn.classList.remove("hidden");
  if (!hasRunningPoll) {
    statusEl.textContent = "正在处理…";
  }
  let displayedLines = 0;

  try {
    while (true) {
      await new Promise(r => setTimeout(r, 400));
      try {
        const job = await api(`/api/job/${jobId}`);
        jobSnapshots.set(jobId, {...job, id: jobId});
        syncTaskControls();
        onProgress?.(job);
        const isWaitingInQueue = Boolean(job.queued) && !job.done && activePollCount > 1;
        updateDownloadMeter(jobId, (job.done || job.queued) ? null : job.transfer);
        if (job.lines && job.lines.length) {
          if (!isWaitingInQueue) {
            statusEl.textContent = job.lines[job.lines.length - 1];
          }
          const offset = job.line_offset || 0;
          job.lines.slice(Math.max(0, displayedLines - offset)).filter(line => line !== job.error)
            .forEach(line => logLine(line));
          displayedLines = offset + job.lines.length;
        }
        if (job.done) {
          releasePoll();
          if (job.error) {
            const cancelled = failureKind(job.error) === "取消";
            if (!activePollCount) statusEl.textContent = cancelled ? "任务已取消。" : "任务失败：" + job.error;
            reportFailure("任务", job.error);
          }
          if (activePollCount === 0) cancelBtn.classList.add("hidden");
          if (typeof onBeforeRefresh === "function") onBeforeRefresh();
          await refresh();
          if (!job.error && actionType === "install") {
            startPostInstallWatcher();
          }
          return !job.error;
        }
      } catch (err) {
        releasePoll();
        reportFailure("读取任务失败", err, false);
        if (activePollCount === 0) {
          statusEl.textContent = "读取任务失败：" + err.message;
          cancelBtn.classList.add("hidden");
        }
        return false;
      }
    }
  } finally {
    updateDownloadMeter(jobId, null);
    releasePoll();
  }
}
