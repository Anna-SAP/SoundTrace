"use strict";

// Both browser packages use the same source. Chromium uses a service worker and
// Firefox uses a background page. Neither needs a content script or site access.
const api = globalThis.browser ?? globalThis.chrome;
const hostName = "com.soundtrace.bridge";
const watchdog = "soundtrace-reconnect";
let connection = null;
let retryTimer;
let delayMs = 1000;

function browserName() {
  const ua = navigator.userAgent;
  if (typeof api.runtime.getBrowserInfo === "function") return "Firefox";
  if (/Comet\//i.test(ua)) return "Comet";
  if (/Edg\//i.test(ua)) return "Edge";
  if (/Chrome\//i.test(ua)) return "Chrome";
  return "Chromium";
}

function queueRetry() {
  if (retryTimer !== undefined) return;
  retryTimer = setTimeout(() => {
    retryTimer = undefined;
    connect();
  }, delayMs);
  delayMs = Math.min(60000, delayMs * 2);
}

function disconnected(current) {
  if (current !== connection) return;
  connection = null;
  // Retain backoff for hosts that start and immediately exit.
  if (Date.now() - current.openedAt > 15000) delayMs = 1000;
  queueRetry();
}

function failConnection(current) {
  disconnected(current);
  try {
    current.port.disconnect();
  } catch {
    // The browser may already have released the native port.
  }
}

function connect() {
  if (connection) return;
  clearTimeout(retryTimer);
  retryTimer = undefined;
  let port;
  try {
    port = api.runtime.connectNative(hostName);
  } catch {
    queueRetry();
    return;
  }
  const current = {
    port, openedAt: Date.now(), records: new Map(), pending: new Set(),
    refreshing: false, dirty: false
  };
  connection = current;
  port.onDisconnect.addListener(() => {
    // Read Chrome's lastError inside the callback, including when the host
    // isn't installed yet. Firefox exposes the error on the port instead.
    void api.runtime.lastError;
    disconnected(current);
  });
  port.onMessage.addListener(message => { void runCommand(current, message); });
  refresh();
}

// A muted tab that still plays stays listed, so that it can be unmuted from SoundTrace.
// Browsers report such a tab as audible even though nothing is heard.
function isListed(tab) {
  return Number.isInteger(tab.id) && tab.id >= 0 && tab.audible === true;
}

function isMuted(tab) {
  return tab.mutedInfo?.muted === true;
}

function refresh() {
  if (!connection) return;
  connection.dirty = true;
  if (!connection.refreshing) void publishSnapshots(connection);
}

async function publishSnapshots(current) {
  current.refreshing = true;
  try {
    while (current === connection && current.dirty) {
      current.dirty = false;
      const tabs = await api.tabs.query({ audible: true });
      // A query can finish after the browser has delivered a newer tab event.
      if (current !== connection || current.dirty) continue;

      const records = new Map();
      const rows = [];
      for (const tab of tabs) {
        if (!isListed(tab)) continue;
        const previous = current.records.get(tab.id);
        // The URL stays in browser memory. Only title, id and token cross the port.
        const url = tab.url ?? "";
        const token = previous && previous.url === url ? previous.token : crypto.randomUUID();
        records.set(tab.id, { token, url });
        const title = (tab.title || "未命名标签页").slice(0, 512);
        rows.push({ id: tab.id, token, title, muted: isMuted(tab) });
      }
      current.records = records;
      current.port.postMessage({ type: "snapshot", browser: browserName(), tabs: rows });
    }
  } catch {
    failConnection(current);
  } finally {
    current.refreshing = false;
  }
}

class TabActionError extends Error {}

async function runCommand(current, message) {
  if (current !== connection || message?.type !== "command" ||
      typeof message.requestId !== "string" || !message.requestId || message.requestId.length > 128) return;
  const { requestId, action, tabId, token } = message;
  let error;
  let reserved = false;
  try {
    if (!["close", "mute", "unmute", "focus"].includes(action)) throw new TabActionError("操作不受支持");
    const listed = current.records.get(tabId);
    if (!listed || listed.token !== token) throw new TabActionError("标签页已发生变化，请重新选择");
    if (current.pending.has(tabId)) throw new TabActionError("正在处理此标签页");
    current.pending.add(tabId);
    reserved = true;
    const tab = await api.tabs.get(tabId);
    if (current !== connection) return;
    if (current.records.get(tabId)?.token !== token || (tab.url ?? "") !== listed.url) {
      throw new TabActionError("标签页已发生变化，请重新选择");
    }
    // Unmuting only gives back sound that the user turned off, so it is also allowed for a
    // tab that has just gone quiet. Every other action needs the tab to still be playing.
    if (action === "unmute" ? !isMuted(tab) : !isListed(tab) || (action === "mute" && isMuted(tab))) {
      throw new TabActionError("标签页已发生变化，请重新选择");
    }
    switch (action) {
      case "close":
        await api.tabs.remove(tabId);
        break;
      case "mute":
      case "unmute":
        await api.tabs.update(tabId, { muted: action === "mute" });
        break;
      case "focus": {
        const activeTab = await api.tabs.update(tabId, { active: true });
        const window = await api.windows.get(activeTab.windowId);
        if (window.state === "minimized") await api.windows.update(window.id, { state: "normal" });
        await api.windows.update(window.id, { focused: true });
        break;
      }
    }
  } catch (cause) {
    // Browser error messages can include page URLs. Only send our own explanations.
    error = cause instanceof TabActionError ? cause.message : "浏览器无法完成操作，请重新选择标签页。";
  } finally {
    if (reserved) current.pending.delete(tabId);
  }
  if (current !== connection) return;
  try {
    current.port.postMessage(error ? { type: "result", requestId, ok: false, error }
                                   : { type: "result", requestId, ok: true });
    refresh();
  } catch {
    failConnection(current);
  }
}

api.tabs.onUpdated.addListener((id, change, tab) => {
  if (!connection) return;
  // Muting keeps the token: the tab still shows the same page.
  if (change.audible === false || change.url !== undefined || change.status === "loading") {
    connection.records.delete(id);
  }
  if (change.audible !== undefined || change.mutedInfo !== undefined ||
      (tab.audible && (change.title !== undefined || change.url !== undefined ||
                       change.status !== undefined))) refresh();
});

function invalidate(id) {
  connection?.records.delete(id);
  refresh();
}

api.tabs.onRemoved.addListener(invalidate);
api.tabs.onCreated.addListener(tab => { if (tab.audible) refresh(); });
api.tabs.onReplaced?.addListener((_added, removed) => invalidate(removed));
api.runtime.onStartup.addListener(connect);
api.runtime.onInstalled.addListener(connect);
api.alarms.onAlarm.addListener(alarm => {
  if (alarm.name !== watchdog) return;
  if (connection) refresh();
  else connect();
});
// Alarms wake a suspended MV3 worker after a failed connection; a live native
// port keeps it awake during normal operation. Recreate the alarm on startup.
api.alarms.create(watchdog, { periodInMinutes: 1 });
connect();
