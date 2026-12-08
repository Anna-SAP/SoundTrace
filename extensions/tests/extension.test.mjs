import assert from "node:assert/strict";
import { createHash, randomUUID } from "node:crypto";
import { readFile } from "node:fs/promises";
import { setImmediate } from "node:timers/promises";
import test from "node:test";
import vm from "node:vm";

const read = path => readFile(new URL(path, import.meta.url), "utf8");
const source = await read("../chromium/background.js");

function event() {
  const listeners = [];
  return {
    addListener: fn => listeners.push(fn),
    emit: (...args) => listeners.forEach(fn => fn(...args))
  };
}

function makeBrowser({ firefox = false, rows = [] } = {}) {
  const tabs = new Map(rows.map(tab => [tab.id, tab]));
  const ports = [], actions = [], timers = new Map();
  let nextTimer = 0;
  const api = {
    runtime: {
      onInstalled: event(), onStartup: event(),
      connectNative(name) {
        assert.equal(name, "com.soundtrace.bridge");
        const port = {
          onDisconnect: event(), onMessage: event(), messages: [],
          postMessage(value) { this.messages.push(JSON.parse(JSON.stringify(value))); },
          disconnect() { this.onDisconnect.emit(); }
        };
        ports.push(port);
        return port;
      }
    },
    tabs: {
      onRemoved: event(), onReplaced: event(), onCreated: event(), onUpdated: event(),
      async query(query) {
        assert.equal(query.audible, true);
        return Array.from(tabs.values()).filter(tab => tab.audible);
      },
      async get(id) {
        const tab = tabs.get(id);
        if (!tab) throw new Error("Tab closed");
        return tab;
      },
      async update(id, detail) {
        actions.push(["update", id, JSON.parse(JSON.stringify(detail))]);
        const tab = tabs.get(id);
        if (detail.muted) tab.mutedInfo = { muted: true };
        return tab;
      },
      async remove(id) { actions.push(["remove", id]); tabs.delete(id); }
    },
    windows: {
      async get(id) { return { id, state: "minimized" }; },
      async update(id, detail) { actions.push(["window", id, JSON.parse(JSON.stringify(detail))]); }
    },
    alarms: { onAlarm: event(), create() {} }
  };
  if (firefox) api.runtime.getBrowserInfo = () => {};
  vm.runInNewContext(source, {
    [firefox ? "browser" : "chrome"]: api, crypto: { randomUUID },
    navigator: { userAgent: firefox ? "Firefox/140" : "Chrome/142 Edg/142" },
    setTimeout(fn, delay) { timers.set(++nextTimer, { fn, delay }); return nextTimer; },
    clearTimeout(id) { timers.delete(id); }
  });
  return { api, actions, ports, tabs, timers };
}

function tab(id, extra = {}) {
  return { id, windowId: 5, title: "A track", url: "https://private.example/", audible: true, ...extra };
}

function snapshot(port) { return port.messages.filter(m => m.type === "snapshot").at(-1); }
function command(port, row, action) {
  const requestId = randomUUID();
  port.onMessage.emit({ type: "command", requestId, tabId: row.id, token: row.token, action });
  return () => port.messages.find(m => m.type === "result" && m.requestId === requestId);
}

test("manifests load the same JS and retain stable native-host IDs", async () => {
  assert.equal(source, await read("../firefox/background.js"));
  const chrome = JSON.parse(await read("../chromium/manifest.json"));
  const firefox = JSON.parse(await read("../firefox/manifest.json"));
  const keyHash = createHash("sha256").update(Buffer.from(chrome.key, "base64")).digest("hex");
  const id = Array.from(keyHash.slice(0, 32), c => String.fromCharCode(97 + parseInt(c, 16))).join("");
  assert.equal(id, "deijcjkkdeembbbcifbngpeapglmchdc");
  assert.equal(firefox.browser_specific_settings.gecko.id, "soundtrace@local.invalid");
});

for (const firefox of [false, true]) {
  test((firefox ? "Firefox" : "Chromium") + " lists all audible unmuted tabs, sends only title and identifiers", async () => {
    const { ports } = makeBrowser({ firefox, rows: [tab(1), tab(2), tab(3, { audible: false }), tab(4, { mutedInfo: { muted: true } })] });
    await setImmediate();
    const initial = snapshot(ports[0]);
    assert.equal(initial.browser, firefox ? "Firefox" : "Edge");
    assert.deepEqual(initial.tabs.map(x => x.id), [1, 2]);
    assert.ok(initial.tabs.every(row => Object.keys(row).sort().join(",") === "id,title,token"));
    assert.notEqual(initial.tabs[0].token, initial.tabs[1].token);
  });
}

test("reuses tokens on title changes and rejects stale actions after same-URL reload", async () => {
  const { api, ports, actions, tabs } = makeBrowser({ rows: [tab(4)] });
  await setImmediate();
  const port = ports[0], initial = snapshot(port).tabs[0];
  const current = tabs.get(4);
  current.title = "Second title";
  api.tabs.onUpdated.emit(4, { title: current.title }, current);
  await setImmediate();
  assert.equal(snapshot(port).tabs[0].token, initial.token);
  api.tabs.onUpdated.emit(4, { status: "loading" }, current);
  const result = command(port, initial, "close");
  await setImmediate();
  assert.equal(result().ok, false);
  assert.notEqual(snapshot(port).tabs[0].token, initial.token);
  assert.deepEqual(actions, []);
});

test("checks current browser state again when a close arrives before the silence event", async () => {
  const { ports, actions, tabs } = makeBrowser({ rows: [tab(4)] });
  await setImmediate();
  const port = ports[0], initial = snapshot(port).tabs[0];
  tabs.get(4).audible = false;
  const result = command(port, initial, "close");
  await setImmediate();
  assert.equal(result().ok, false);
  assert.deepEqual(actions, []);
  assert.deepEqual(snapshot(port).tabs, []);
});

test("focus, mute and close address the selected tab only", async () => {
  const { ports, actions } = makeBrowser({ rows: [tab(1), tab(2)] });
  await setImmediate();
  const port = ports[0], [first, second] = snapshot(port).tabs;
  const focus = command(port, first, "focus");
  await setImmediate();
  assert.equal(focus().ok, true);
  const mute = command(port, first, "mute");
  const close = command(port, second, "close");
  await setImmediate();
  assert.equal(mute().ok, true);
  assert.equal(close().ok, true);
  assert.deepEqual(actions, [
    ["update", 1, { active: true }], ["window", 5, { state: "normal" }],
    ["window", 5, { focused: true }], ["update", 1, { muted: true }], ["remove", 2]
  ]);
  assert.deepEqual(snapshot(port).tabs, []);
});

test("out-of-date in-flight query cannot overwrite the newer silent state", async () => {
  const { api, ports, tabs } = makeBrowser({ rows: [tab(1)] });
  await setImmediate();
  const port = ports[0], realQuery = api.tabs.query;
  let finishOldQuery;
  api.tabs.query = () => new Promise(resolve => { finishOldQuery = resolve; });
  api.alarms.onAlarm.emit({ name: "soundtrace-reconnect" });
  tabs.get(1).audible = false;
  api.tabs.onUpdated.emit(1, { audible: false }, tabs.get(1));
  api.tabs.query = realQuery;
  finishOldQuery([tab(1)]);
  await setImmediate();
  assert.deepEqual(snapshot(port).tabs, []);
  assert.equal(port.messages.length, 2);
});

test("reconnects on alarm and ignores delayed callbacks and commands from the prior host", async () => {
  const { api, ports, actions, timers } = makeBrowser({ rows: [tab(4)] });
  await setImmediate();
  const original = ports[0], row = snapshot(original).tabs[0];
  original.disconnect();
  assert.equal(timers.size, 1);
  api.alarms.onAlarm.emit({ name: "soundtrace-reconnect" });
  await setImmediate();
  assert.equal(ports.length, 2);
  assert.equal(timers.size, 0);
  const newRow = snapshot(ports[1]).tabs[0];
  assert.notEqual(newRow.token, row.token);
  original.disconnect();
  command(original, row, "close");
  const stale = command(ports[1], row, "close");
  await setImmediate();
  assert.equal(stale().ok, false);
  assert.deepEqual(actions, []);
});
