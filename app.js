'use strict';

/* ============================================================================
 * Pure Display Constants (Single Source of Truth lives in C# SwearTracker.Core)
 * ========================================================================== */

const LEVEL_POINTS = { 1: 1, 2: 3, 3: 5 };

const LEVEL_META = {
  1: { label: 'Lv.1 轻度', points: 1, cls: 'lv1' },
  2: { label: 'Lv.2 中度', points: 3, cls: 'lv2' },
  3: { label: 'Lv.3 核弹', points: 5, cls: 'lv3' }
};

const RANKS = [
  { min: 0, title: '佛系新人' },
  { min: 10, title: '微温打工人' },
  { min: 40, title: '键盘起火者' },
  { min: 100, title: '工位喷火龙' },
  { min: 250, title: '祖安预备役' },
  { min: 600, title: '高压核反应堆' },
  { min: 1500, title: '祖安战神' },
  { min: 3000, title: '人形核武·职场传奇' }
];

const QUICK_BUTTON_WORDS = [
  '卧槽', '草', '傻逼', '他妈的', '操蛋', 'fuck',
  'shit', 'wtf', '离谱', '操你妈', 'bullshit', '蛋疼'
];

const DEFAULT_ALLOWED_APPS = [
  'weixin', 'wechat', 'wechatappex', 'wxwork', 'dingtalk', 'feishu', 'lark',
  'qq', 'qqnt', 'tim', 'slack', 'teams', 'ms-teams', 'discord', 'telegram',
  'chrome', 'msedge', 'msedgewebview2', 'firefox', 'brave', 'opera',
  'antigravity', 'cursor', 'windsurf', 'trae', 'chatgpt', 'claude', 'doubao', 'kimi', 'yuanbao',
  'notepad', 'notepad++', 'code', 'winword', 'excel', 'powerpnt', 'outlook', 'olk', 'onenote',
  'wps', 'obsidian', 'notion', 'typora', 'sublime_text', 'idea64', 'pycharm64', 'devenv'
];

const FOCUS_MODE_LABELS = {
  UiaReadable: 'UIA 可读（已禁 Raw 防重算）',
  UiaUnreadableSafe: 'Raw 拼音兜底模式',
  BlockedPermanent: '终端 / 密码管理器（永久安全拦截）',
  BlockedNotWhitelisted: '非白名单应用（已跳过）',
  BlockedPassword: '密码输入框（安全拦截）',
  UnknownUnsafe: '未知窗口 / 等待焦点'
};

const HOTKEY_STATUS_META = {
  ok: { text: '✅ 已生效', cls: 'ok' },
  conflict: { text: '⚠️ 热键冲突', cls: 'conflict' },
  invalid: { text: '❌ 格式无效', cls: 'invalid' },
  disabled: { text: '⚪ 未启用', cls: 'disabled' }
};

const SOURCE_LABELS = {
  uia: 'UIA',
  raw_pinyin: '拼音兜底',
  web_typing: '手动输入',
  quick: '快捷按钮',
  hotkey: '快捷键'
};

const RELOAD_GUARD_KEY = 'swear_tracker_401_reload_ts';

/* ============================================================================
 * Formatting Helpers
 * ========================================================================== */

function getLocalDateKey(ts) {
  const d = new Date(ts);
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

function formatDateTime(ts) {
  if (!ts) return '';
  const d = new Date(ts);
  if (Number.isNaN(d.getTime())) return '';
  const y = d.getFullYear();
  const m = String(d.getMonth() + 1).padStart(2, '0');
  const day = String(d.getDate()).padStart(2, '0');
  const hh = String(d.getHours()).padStart(2, '0');
  const mm = String(d.getMinutes()).padStart(2, '0');
  const ss = String(d.getSeconds()).padStart(2, '0');
  return `${y}-${m}-${day} ${hh}:${mm}:${ss}`;
}

function formatTimeShort(ts) {
  if (!ts) return '';
  const d = new Date(ts);
  if (Number.isNaN(d.getTime())) return '';
  const hh = String(d.getHours()).padStart(2, '0');
  const mm = String(d.getMinutes()).padStart(2, '0');
  const ss = String(d.getSeconds()).padStart(2, '0');
  return `${hh}:${mm}:${ss}`;
}

function normalizeAppName(raw) {
  let clean = String(raw || '').trim().toLowerCase();
  if (clean.endsWith('.exe')) {
    clean = clean.slice(0, -4);
  }
  return clean;
}

function mapKeyEventToHotkeySpec(e) {
  const modNames = new Set(['Control', 'Alt', 'Shift', 'Meta', 'OS']);
  if (modNames.has(e.key)) return null;

  const mods = [];
  if (e.ctrlKey) mods.push('Ctrl');
  if (e.altKey) mods.push('Alt');
  if (e.shiftKey) mods.push('Shift');
  if (e.metaKey) mods.push('Win');

  if (mods.length === 0) return null;

  let keyToken = '';
  const code = e.code || '';
  if (/^Key([A-Z])$/.test(code)) {
    keyToken = code.slice(3);
  } else if (/^Digit([0-9])$/.test(code)) {
    keyToken = code.slice(5);
  } else if (/^F([1-9]|1[0-2])$/.test(code)) {
    keyToken = code;
  } else if (code === 'Space') {
    keyToken = 'Space';
  } else if (code === 'Pause') {
    keyToken = 'Pause';
  } else if (code === 'Insert') {
    keyToken = 'Insert';
  } else if (code === 'Delete') {
    keyToken = 'Delete';
  } else if (code === 'Home') {
    keyToken = 'Home';
  } else if (code === 'End') {
    keyToken = 'End';
  } else if (code === 'PageUp') {
    keyToken = 'PageUp';
  } else if (code === 'PageDown') {
    keyToken = 'PageDown';
  } else if (e.key && /^[a-zA-Z0-9]$/.test(e.key)) {
    keyToken = e.key.toUpperCase();
  }

  if (!keyToken) return null;
  return `${mods.join('+')}+${keyToken}`;
}

/* ============================================================================
 * Browser Application Controller
 * ========================================================================== */

if (typeof document !== 'undefined') {
  let authToken = '';
  let state = null;
  let stats = null;
  let rules = null;
  let status = null;
  let achDefMap = new Map();

  let activeAchFilter = 'all';
  let activeLexFilter = 'all';
  let editingAchId = null;
  let confirmCallback = null;

  let eventSource = null;
  let sseState = 'offline';
  let statusPollTimer = null;
  let reloadDebounceTimer = null;
  let reloadingForAuth = false;

  // In-page Toast Queue & Deduplication
  const toastQueue = [];
  const shownToastKeys = new Set();
  let activeToasts = 0;
  const MAX_VISIBLE_TOASTS = 2;
  let audioCtx = null;

  function readAuthToken() {
    const meta = document.querySelector('meta[name="swear-tracker-token"]');
    return meta ? String(meta.getAttribute('content') || '').trim() : '';
  }

  function cleanupLegacyServiceWorkers() {
    if ('serviceWorker' in navigator) {
      navigator.serviceWorker.getRegistrations()
        .then((regs) => Promise.all(regs.map((r) => r.unregister())))
        .catch(() => {});
    }
    if (typeof caches !== 'undefined' && caches.keys) {
      caches.keys()
        .then((keys) => Promise.all(keys.map((k) => caches.delete(k))))
        .catch(() => {});
    }
  }

  function setConnectionBanner(message) {
    const banner = document.getElementById('connection-banner');
    if (!banner) return;
    if (!message) {
      banner.textContent = '';
      banner.classList.add('hidden');
      return;
    }
    banner.textContent = message;
    banner.classList.remove('hidden');
  }

  function setSseBadge(nextState) {
    sseState = nextState;
    const badge = document.getElementById('sse-status-badge');
    if (!badge) return;
    badge.classList.remove('connected', 'reconnecting', 'offline');
    if (nextState === 'connected') {
      badge.classList.add('connected');
      badge.textContent = 'SSE 实时已连接';
    } else if (nextState === 'reconnecting') {
      badge.classList.add('reconnecting');
      badge.textContent = 'SSE 重连中...';
    } else {
      badge.classList.add('offline');
      badge.textContent = '服务未连接';
    }
  }

  function handleAuthExpired() {
    if (reloadingForAuth) return;
    reloadingForAuth = true;

    if (eventSource) {
      try { eventSource.close(); } catch {}
      eventSource = null;
    }

    const now = Date.now();
    let lastReload = 0;
    try {
      lastReload = Number(sessionStorage.getItem(RELOAD_GUARD_KEY) || 0);
    } catch {}

    if (now - lastReload > 2000) {
      try { sessionStorage.setItem(RELOAD_GUARD_KEY, String(now)); } catch {}
      location.reload();
      return;
    }

    setSseBadge('offline');
    setConnectionBanner('后端会话令牌已刷新，请手动刷新页面重新连接 SwearTrackerHelper.exe。');
  }

  async function apiFetch(path, options) {
    const opts = options || {};
    const headers = Object.assign({}, opts.headers || {});
    if (authToken) {
      headers['X-Auth-Token'] = authToken;
    }

    let body = opts.body;
    if (opts.json !== undefined) {
      headers['Content-Type'] = 'application/json; charset=utf-8';
      body = JSON.stringify(opts.json);
    }

    const res = await fetch(path, {
      method: opts.method || 'GET',
      headers,
      body,
      cache: 'no-store'
    });

    if (res.status === 401) {
      handleAuthExpired();
      throw new Error('会话已过期，正在重新加载...');
    }

    if (opts.rawResponse) {
      if (!res.ok) {
        throw new Error(`请求失败 (HTTP ${res.status})`);
      }
      return res;
    }

    const text = await res.text();
    let data = null;
    if (text) {
      try {
        data = JSON.parse(text);
      } catch {
        data = null;
      }
    }

    if (!res.ok) {
      const msg = (data && data.error) ? String(data.error) : `HTTP ${res.status}`;
      throw new Error(msg);
    }

    return data;
  }

  function rebuildDerivedMaps() {
    achDefMap = new Map();
    if (rules && Array.isArray(rules.achievements)) {
      for (const def of rules.achievements) {
        achDefMap.set(def.id, def);
      }
    }
  }

  async function loadBootstrap() {
    const data = await apiFetch('/api/bootstrap');
    state = data.state;
    stats = data.stats;
    rules = data.rules;
    status = data.status || {};
    rebuildDerivedMaps();
    setConnectionBanner('');
    renderAll();
  }

  async function refreshStatusOnly() {
    if (!authToken) return;
    try {
      const nextStatus = await apiFetch('/api/status');
      status = nextStatus || {};
      if (state && state.settings && typeof status.monitoringEnabled === 'boolean') {
        state.settings.monitoringEnabled = status.monitoringEnabled;
      }
      renderMonitorStatus();
      renderHeader();
      renderAppWhitelist();
      renderHotkeyStatuses();
      setConnectionBanner('');
    } catch (err) {
      if (!reloadingForAuth) {
        setSseBadge('offline');
        setConnectionBanner(`无法连接本地服务：${err.message}（请确认 SwearTrackerHelper.exe 正在运行）`);
      }
    }
  }

  function scheduleBootstrapReload() {
    clearTimeout(reloadDebounceTimer);
    reloadDebounceTimer = setTimeout(() => {
      loadBootstrap().catch((err) => {
        if (!reloadingForAuth) {
          setConnectionBanner(`同步状态失败：${err.message}`);
        }
      });
    }, 120);
  }

  /* ---- SSE Live Connection ---- */
  function connectSse() {
    if (!authToken) return;
    if (eventSource) {
      try { eventSource.close(); } catch {}
      eventSource = null;
    }

    setSseBadge('reconnecting');
    const url = `/events?token=${encodeURIComponent(authToken)}`;
    const es = new EventSource(url);
    eventSource = es;

    es.addEventListener('connected', () => {
      setSseBadge('connected');
      setConnectionBanner('');
    });

    es.addEventListener('swear_logged', (ev) => {
      try {
        const outcome = JSON.parse(ev.data);
        applyRecordOutcome(outcome);
      } catch (err) {
        console.warn('Invalid swear_logged payload:', err);
      }
    });

    es.addEventListener('achievement_unlocked', (ev) => {
      try {
        const unlockedList = JSON.parse(ev.data);
        if (Array.isArray(unlockedList) && unlockedList.length > 0) {
          mergeUnlockedAchievements(unlockedList);
          renderAll();
        }
      } catch (err) {
        console.warn('Invalid achievement_unlocked payload:', err);
      }
    });

    es.addEventListener('state_changed', () => {
      scheduleBootstrapReload();
    });

    es.addEventListener('status_changed', (ev) => {
      try {
        const payload = JSON.parse(ev.data);
        if (state && state.settings && typeof payload.monitoringEnabled === 'boolean') {
          state.settings.monitoringEnabled = payload.monitoringEnabled;
        }
        if (status && typeof payload.monitoringEnabled === 'boolean') {
          status.monitoringEnabled = payload.monitoringEnabled;
        }
        renderMonitorStatus();
        renderHeader();
        refreshStatusOnly();
      } catch {
        refreshStatusOnly();
      }
    });

    es.onerror = () => {
      if (reloadingForAuth) return;
      setSseBadge('reconnecting');
      // EventSource does not expose HTTP 401 status; probe /api/status to detect token rotation
      apiFetch('/api/status').then((nextStatus) => {
        if (nextStatus) {
          status = nextStatus;
          renderMonitorStatus();
        }
      }).catch(() => {
        if (!reloadingForAuth) {
          setSseBadge('offline');
          setConnectionBanner('与 SwearTrackerHelper.exe 的实时连接已断开，正在尝试重连...');
        }
      });
    };
  }

  function applyRecordOutcome(outcome) {
    if (!outcome || !state) return;
    if (outcome.log && outcome.log.id) {
      if (!Array.isArray(state.logs)) state.logs = [];
      const exists = state.logs.some((item) => item && item.id === outcome.log.id);
      if (!exists) {
        state.logs.push(outcome.log);
      }
    }
    if (outcome.stats) {
      stats = outcome.stats;
    }
    if (Array.isArray(outcome.newlyUnlocked) && outcome.newlyUnlocked.length > 0) {
      mergeUnlockedAchievements(outcome.newlyUnlocked);
    }
    renderAll();
  }

  function mergeUnlockedAchievements(unlockedList) {
    if (!state || !Array.isArray(state.achievements)) return;
    for (const ach of unlockedList) {
      if (!ach || !ach.id) continue;
      const target = state.achievements.find((a) => a.id === ach.id);
      if (target) {
        target.unlocked = true;
        target.unlocked_at = ach.unlocked_at || target.unlocked_at;
        if (ach.roast_quote) target.roast_quote = ach.roast_quote;
      }
      enqueueAchievementToast(ach);
    }
  }

  /* ---- Web Audio Fallback Chime (only when Win32 desktop toast is disabled) ---- */
  function playWebFallbackChime() {
    if (!state || !state.settings) return;
    if (!state.settings.soundEnabled || state.settings.desktopToastEnabled) return;

    const Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx) return;
    try {
      if (!audioCtx) audioCtx = new Ctx();
      if (audioCtx.state === 'suspended') audioCtx.resume();
      const now = audioCtx.currentTime;

      const notes = [
        { freq: 783.99, start: 0.0, dur: 0.28, gain: 0.14 },
        { freq: 987.77, start: 0.09, dur: 0.32, gain: 0.13 },
        { freq: 1174.66, start: 0.18, dur: 0.42, gain: 0.13 },
        { freq: 1567.98, start: 0.27, dur: 0.65, gain: 0.11 }
      ];

      notes.forEach((n) => {
        const osc = audioCtx.createOscillator();
        const osc2 = audioCtx.createOscillator();
        const gain = audioCtx.createGain();

        osc.type = 'triangle';
        osc2.type = 'sine';
        osc.frequency.setValueAtTime(n.freq, now + n.start);
        osc2.frequency.setValueAtTime(n.freq * 2, now + n.start);

        gain.gain.setValueAtTime(0.0001, now + n.start);
        gain.gain.linearRampToValueAtTime(n.gain, now + n.start + 0.015);
        gain.gain.exponentialRampToValueAtTime(0.0001, now + n.start + n.dur);

        osc.connect(gain);
        osc2.connect(gain);
        gain.connect(audioCtx.destination);

        osc.start(now + n.start);
        osc2.start(now + n.start);
        osc.stop(now + n.start + n.dur + 0.02);
        osc2.stop(now + n.start + n.dur + 0.02);
      });
    } catch (err) {
      console.warn('Web Audio chime failed:', err);
    }
  }

  /* ---- Steam Achievement In-Page Toast Queue ---- */
  function enqueueAchievementToast(ach, skipDedupe) {
    if (!ach) return;
    const key = `${ach.id || 'demo'}:${ach.unlocked_at || ''}`;
    if (!skipDedupe) {
      if (shownToastKeys.has(key)) return;
      shownToastKeys.add(key);
    }
    toastQueue.push(ach);
    pumpToastQueue();
  }

  function pumpToastQueue() {
    if (activeToasts >= MAX_VISIBLE_TOASTS || toastQueue.length === 0) return;
    const ach = toastQueue.shift();
    activeToasts += 1;
    showSteamToast(ach);
  }

  function showSteamToast(ach) {
    const container = document.getElementById('toast-container');
    const def = achDefMap.get(ach.id);
    const icon = def ? def.icon : '🏆';

    const el = document.createElement('div');
    el.className = 'steam-toast';
    el.setAttribute('role', 'status');

    const closeBtn = document.createElement('button');
    closeBtn.type = 'button';
    closeBtn.className = 'toast-close';
    closeBtn.textContent = '✕';
    closeBtn.setAttribute('aria-label', '关闭弹窗');

    const top = document.createElement('div');
    top.className = 'toast-top';

    const iconBox = document.createElement('div');
    iconBox.className = 'toast-icon';
    iconBox.textContent = icon;

    const main = document.createElement('div');
    main.className = 'toast-main';

    const kicker = document.createElement('div');
    kicker.className = 'toast-kicker';
    kicker.textContent = '成就已解锁 · ACHIEVEMENT UNLOCKED';

    const title = document.createElement('div');
    title.className = 'toast-title';
    title.textContent = ach.name || '成就解锁';

    const cond = document.createElement('div');
    cond.className = 'toast-cond';
    cond.textContent = ach.desc || '';

    const time = document.createElement('div');
    time.className = 'toast-time';
    time.textContent = ach.unlocked_at ? `解锁于 ${formatTimeShort(ach.unlocked_at)}` : '演示弹窗';

    main.append(kicker, title, cond, time);
    top.append(iconBox, main);

    const roast = document.createElement('div');
    roast.className = 'toast-roast';
    roast.textContent = `“${ach.roast_quote || ''}”`;

    el.append(closeBtn, top, roast);
    container.appendChild(el);

    playWebFallbackChime();

    let dismissed = false;
    let timer = null;

    function dismiss() {
      if (dismissed) return;
      dismissed = true;
      clearTimeout(timer);
      el.classList.add('leaving');
      setTimeout(() => {
        el.remove();
        activeToasts = Math.max(0, activeToasts - 1);
        pumpToastQueue();
      }, 280);
    }

    function startTimer() {
      clearTimeout(timer);
      timer = setTimeout(dismiss, 5500);
    }

    closeBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      dismiss();
    });

    el.addEventListener('mouseenter', () => clearTimeout(timer));
    el.addEventListener('mouseleave', startTimer);
    el.addEventListener('click', () => {
      dismiss();
      if (def) openAchievementModal(def.id);
    });

    startTimer();
  }

  /* ---- Manual Input Submission ---- */
  function showSubmitNotice(msg, hits) {
    const preview = document.getElementById('live-preview');
    preview.textContent = '';

    if (Array.isArray(hits) && hits.length > 0) {
      const prefix = document.createElement('span');
      prefix.textContent = msg;
      preview.appendChild(prefix);
      hits.forEach((h) => {
        const tag = document.createElement('span');
        tag.className = `lv-tag lv${h.level}`;
        tag.textContent = `${h.word} +${h.points}`;
        preview.appendChild(tag);
      });
    } else {
      preview.textContent = msg;
    }

    preview.classList.remove('hidden');
    clearTimeout(preview._hideTimer);
    preview._hideTimer = setTimeout(() => {
      preview.classList.add('hidden');
    }, 3200);
  }

  async function submitText(rawText, source) {
    const trimmed = String(rawText || '').trim();
    if (!trimmed) return false;

    try {
      const res = await apiFetch('/api/input', {
        method: 'POST',
        json: { text: trimmed, source: source || 'web_typing' }
      });

      if (!res || !res.matched) {
        if (res && res.stats) {
          stats = res.stats;
          renderHeader();
        }
        showSubmitNotice('未匹配到词库中的词汇，可在「词库与设置」中添加自定义词。');
        return false;
      }

      applyRecordOutcome(res);
      const hits = (res.log && res.log.hits) || [];
      const passion = (res.log && res.log.passion) || 0;
      showSubmitNotice(`✅ 已记录 ${hits.length} 词 (+${passion} 激情)：`, hits);
      return true;
    } catch (err) {
      showSubmitNotice(`❌ 提交失败：${err.message}`);
      return false;
    }
  }

  /* ---- Backend Mutations ---- */
  async function updateSettingsPatch(patch) {
    const res = await apiFetch('/api/settings', {
      method: 'POST',
      json: patch
    });
    if (state && res.settings) state.settings = res.settings;
    if (state && Array.isArray(res.achievements)) state.achievements = res.achievements;
    if (res.stats) stats = res.stats;
    if (res.status) status = res.status;
    renderAll();
    return res;
  }

  async function toggleMonitoring(explicitEnabled) {
    const body = typeof explicitEnabled === 'boolean' ? { enabled: explicitEnabled } : {};
    const res = await apiFetch('/api/monitor/toggle', {
      method: 'POST',
      json: body
    });
    if (state && state.settings && typeof res.monitoringEnabled === 'boolean') {
      state.settings.monitoringEnabled = res.monitoringEnabled;
    }
    if (status && typeof res.monitoringEnabled === 'boolean') {
      status.monitoringEnabled = res.monitoringEnabled;
    }
    renderHeader();
    renderMonitorStatus();
    renderSettingsControls();
    refreshStatusOnly();
  }

  /* ---- Rendering ---- */
  function getRankInfo(passion) {
    let current = RANKS[0];
    let next = null;
    for (let i = 0; i < RANKS.length; i++) {
      if (passion >= RANKS[i].min) {
        current = RANKS[i];
        next = RANKS[i + 1] || null;
      }
    }
    return { current, next };
  }

  function getAchievementProgress(ach) {
    const def = achDefMap.get(ach.id);
    const activeLv3Len = (stats && Array.isArray(stats.activeGrandSlamLv3))
      ? stats.activeGrandSlamLv3.length
      : 0;

    if (ach.unlocked) {
      const tgt = ach.id === 'bilingual_grand_slam'
        ? Math.max(activeLv3Len, 1)
        : (def ? def.target : 1);
      return { current: tgt, target: tgt };
    }

    if (!stats) return { current: 0, target: def ? def.target : 1 };

    switch (ach.id) {
      case 'first_blood': return { current: Math.min(stats.totalHits || 0, 1), target: 1 };
      case 'fragrant_mouth': return { current: Math.min(stats.totalHits || 0, 10), target: 10 };
      case 'emotionally_stable': return { current: Math.min(stats.totalHits || 0, 50), target: 50 };
      case 'keyboard_warrior': return { current: Math.min(stats.totalHits || 0, 100), target: 100 };
      case 'zaun_scholar': return { current: Math.min(stats.totalHits || 0, 500), target: 500 };
      case 'thousand_cuts': return { current: Math.min(stats.totalHits || 0, 1000), target: 1000 };
      case 'global_vision': return { current: Math.min(stats.enHits || 0, 10), target: 10 };
      case 'fuck_expert': return { current: Math.min(stats.fuckHits || 0, 50), target: 50 };
      case 'nuclear_launch': return { current: Math.min(stats.todayLv3Hits || 0, 5), target: 5 };
      case 'anatomy_aesthete': return { current: Math.min(stats.zhAnatomyHits || 0, 20), target: 20 };
      case 'straight_shooter': return { current: Math.min(stats.todayAnatomyHits || 0, 10), target: 10 };
      case 'shitty_day': return { current: Math.min(stats.caodanHits || 0, 15), target: 15 };
      case 'bilingual_grand_slam':
        return { current: stats.unlockedGrandSlamCount || 0, target: Math.max(activeLv3Len, 1) };
      case 'monday_syndrome': {
        const isMon = new Date().getDay() === 1;
        return { current: isMon ? Math.min(stats.todayHits || 0, 20) : 0, target: 20 };
      }
      default:
        return { current: 0, target: def ? def.target : 1 };
    }
  }

  function renderHeader() {
    if (!state || !stats) return;

    document.getElementById('kpi-today').textContent = String(stats.todayHits || 0);
    document.getElementById('kpi-total').textContent = String(stats.totalHits || 0);
    document.getElementById('kpi-passion').textContent = String(stats.totalPassion || 0);

    const achs = state.achievements || [];
    const unlockedCount = achs.filter((a) => a.unlocked).length;
    document.getElementById('kpi-achievements').textContent = `${unlockedCount} / ${achs.length}`;

    const totalPassion = stats.totalPassion || 0;
    const { current, next } = getRankInfo(totalPassion);
    document.getElementById('rank-badge').textContent = current.title;
    document.getElementById('rank-next').textContent = next
      ? `距「${next.title}」还差 ${next.min - totalPassion} 激情值`
      : '已登顶最高段位 · 无可匹敌';

    const monitoring = Boolean(state.settings && state.settings.monitoringEnabled);
    const monBtn = document.getElementById('btn-monitor-header');
    monBtn.classList.toggle('monitor-on', monitoring);
    monBtn.classList.toggle('monitor-off', !monitoring);
    document.getElementById('monitor-header-icon').textContent = monitoring ? '🟢' : '⏸️';
    document.getElementById('monitor-header-label').textContent = monitoring ? '监听中' : '已暂停';

    const soundOn = Boolean(state.settings && state.settings.soundEnabled);
    document.getElementById('sound-icon').textContent = soundOn ? '🔊' : '🔇';
  }

  function renderMonitorStatus() {
    if (!state) return;
    const s = state.settings || {};
    const st = status || {};
    const monitoring = typeof st.monitoringEnabled === 'boolean'
      ? st.monitoringEnabled
      : Boolean(s.monitoringEnabled);

    const badge = document.getElementById('monitor-state-badge');
    badge.classList.toggle('is-active', monitoring);
    badge.classList.toggle('is-paused', !monitoring);
    badge.textContent = monitoring ? '🟢 监听中' : '⏸️ 已暂停';

    const modeText = s.monitorAllApps !== false ? '全局应用模式' : '仅白名单模式';
    document.getElementById('monitor-state-text').textContent = monitoring
      ? `全局 Raw Input + UIA 延迟补读运行中（${modeText}）`
      : '全局监听已暂停（不会捕获其他窗口输入，可随时恢复）';

    document.getElementById('btn-monitor-toggle').textContent = monitoring ? '⏸️ 暂停监听' : '▶️ 恢复监听';

    const focusApp = st.activeFocusApp ? String(st.activeFocusApp) : '暂无 / 本面板';
    document.getElementById('status-focus-app').textContent = focusApp;

    const modeKey = st.activeFocusMode || 'UnknownUnsafe';
    document.getElementById('status-focus-mode').textContent = FOCUS_MODE_LABELS[modeKey] || modeKey;

    const rawLabel = st.rawRegistered ? 'Raw 就绪' : 'Raw 未就绪';
    const uiaReads = Number(st.uiaReads || 0);
    const rawKeys = Number(st.rawKeyDownCount || 0);
    document.getElementById('status-raw-info').textContent = `${rawLabel} · UIA ${uiaReads} / Raw ${rawKeys}`;

    const hkStatus = st.hotkeyStatus || {};
    const hasConflict = Object.values(hkStatus).some((v) => v === 'conflict' || v === 'invalid');
    const hkHint = document.getElementById('status-hotkey-hint');
    const hkP = s.hotkeyToggleMonitor || '未设';
    const hkO = s.hotkeyOpenDashboard || '未设';
    hkHint.textContent = hasConflict ? `⚠️ 热键存在冲突/无效（${hkP} / ${hkO}）` : `暂停 ${hkP} · 面板 ${hkO}`;
    hkHint.classList.toggle('has-conflict', hasConflict);
  }

  function renderQuickButtons() {
    if (!rules || !state) return;
    const grid = document.getElementById('quick-grid');
    grid.textContent = '';

    const combined = [...(rules.lexicon || []), ...(state.customLexicon || [])];
    const lexMap = new Map();
    for (const w of combined) {
      if (w && w.word) lexMap.set(w.word.toLowerCase(), w);
    }

    const buttons = [];
    for (const w of QUICK_BUTTON_WORDS) {
      const found = lexMap.get(w.toLowerCase());
      if (found) buttons.push(found);
    }
    if (buttons.length === 0) {
      buttons.push(...combined.slice(0, 8));
    }

    buttons.forEach((item, idx) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `quick-btn lv${item.level}`;

      const wordEl = document.createElement('div');
      wordEl.className = 'quick-word';
      wordEl.textContent = item.word;

      const metaEl = document.createElement('div');
      metaEl.className = 'quick-meta';

      const ptsEl = document.createElement('span');
      const pts = (rules.levelPoints && rules.levelPoints[String(item.level)]) || LEVEL_POINTS[item.level] || 1;
      ptsEl.textContent = `Lv.${item.level} +${pts}`;
      metaEl.appendChild(ptsEl);

      if (idx < 6) {
        const hk = document.createElement('span');
        hk.className = 'quick-hotkey';
        hk.textContent = `Alt+${idx + 1}`;
        metaEl.appendChild(hk);
      }

      btn.append(wordEl, metaEl);
      btn.addEventListener('click', () => {
        submitText(item.word, 'quick');
      });
      grid.appendChild(btn);
    });
  }

  function renderRecentLogs() {
    if (!state) return;
    const list = document.getElementById('recent-logs');
    const hint = document.getElementById('log-count-hint');
    const logs = Array.isArray(state.logs) ? state.logs : [];
    hint.textContent = `共 ${logs.length} 条`;
    list.textContent = '';

    if (logs.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'empty-state';
      empty.textContent = '还没有吐槽记录，在上方输入框发泄一句，或在白名单应用中打字吐槽即可自动捕获！';
      list.appendChild(empty);
      return;
    }

    // Backend stores logs chronologically (oldest -> newest); display newest first
    const slice = logs.slice(-40).reverse();
    for (const log of slice) {
      const item = document.createElement('div');
      item.className = 'log-item';

      const body = document.createElement('div');
      body.className = 'log-body';

      const textEl = document.createElement('div');
      textEl.className = 'log-text';
      const hits = Array.isArray(log.hits) ? log.hits : [];
      const joinedHits = hits.map((h) => h.word).join(' / ');

      if (hits.length > 0 && (!log.text || log.text === joinedHits)) {
        hits.forEach((h, i) => {
          if (i > 0) textEl.appendChild(document.createTextNode(' '));
          const span = document.createElement('span');
          span.className = `hit-token hit-lv${h.level}`;
          span.textContent = h.word;
          textEl.appendChild(span);
        });
      } else {
        textEl.textContent = log.text || joinedHits;
        if (hits.length > 0) {
          const hitRow = document.createElement('div');
          hitRow.className = 'log-hits-row';
          hits.forEach((h) => {
            const tag = document.createElement('span');
            tag.className = `lv-tag lv${h.level}`;
            tag.textContent = `${h.word} +${h.points}`;
            hitRow.appendChild(tag);
          });
          textEl.appendChild(hitRow);
        }
      }

      const metaEl = document.createElement('div');
      metaEl.className = 'log-meta';

      const timeSpan = document.createElement('span');
      timeSpan.textContent = formatDateTime(log.timestampUtcMs);
      metaEl.appendChild(timeSpan);

      const ptsSpan = document.createElement('span');
      ptsSpan.textContent = `命中 ${hits.length} 词 · +${log.passion || 0} 激情值`;
      metaEl.appendChild(ptsSpan);

      if (log.appName && log.appName !== 'web') {
        const appTag = document.createElement('span');
        appTag.className = 'badge app-badge';
        appTag.textContent = log.appName;
        metaEl.appendChild(appTag);
      }

      if (log.source) {
        const srcTag = document.createElement('span');
        srcTag.className = 'badge';
        srcTag.textContent = SOURCE_LABELS[log.source] || log.source;
        metaEl.appendChild(srcTag);
      }

      body.append(textEl, metaEl);
      item.appendChild(body);
      list.appendChild(item);
    }
  }

  function renderAchievementsWall() {
    if (!state) return;
    const grid = document.getElementById('achievement-grid');
    grid.textContent = '';

    const achs = state.achievements || [];
    const total = achs.length;
    const unlockedCount = achs.filter((a) => a.unlocked).length;
    const pct = total ? Math.round((unlockedCount / total) * 100) : 0;
    document.getElementById('ach-progress-text').textContent = `${unlockedCount} / ${total} (${pct}%)`;
    document.getElementById('ach-progress-fill').style.width = `${pct}%`;

    const filtered = achs.filter((a) => {
      if (activeAchFilter === 'all') return true;
      if (activeAchFilter === 'unlocked') return a.unlocked;
      if (activeAchFilter === 'locked') return !a.unlocked;
      return a.category === activeAchFilter;
    });

    if (filtered.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'empty-state';
      empty.textContent = '该分类下暂无成就。';
      grid.appendChild(empty);
      return;
    }

    for (const ach of filtered) {
      const def = achDefMap.get(ach.id);
      const prog = getAchievementProgress(ach);
      const progPct = prog.target > 0 ? Math.min(100, Math.round((prog.current / prog.target) * 100)) : 0;

      const card = document.createElement('div');
      card.className = `ach-card ${ach.unlocked ? 'unlocked' : 'locked'}`;
      if (ach.unlocked) {
        card.title = `“${ach.roast_quote}”`;
      }

      const top = document.createElement('div');
      top.className = 'ach-top';

      const iconBox = document.createElement('div');
      iconBox.className = 'ach-icon';
      iconBox.textContent = ach.unlocked ? (def ? def.icon : '🏆') : '🔒';

      const info = document.createElement('div');
      info.className = 'ach-info';

      const nameRow = document.createElement('div');
      nameRow.className = 'ach-name-row';

      const nameEl = document.createElement('div');
      nameEl.className = 'ach-name';
      nameEl.textContent = ach.name;

      const catEl = document.createElement('span');
      catEl.className = 'badge';
      catEl.textContent = ach.category;

      nameRow.append(nameEl, catEl);

      const descEl = document.createElement('div');
      descEl.className = 'ach-desc';
      descEl.textContent = ach.desc;

      info.append(nameRow, descEl);
      top.append(iconBox, info);
      card.appendChild(top);

      if (ach.unlocked) {
        const quoteEl = document.createElement('div');
        quoteEl.className = 'ach-quote-preview';
        quoteEl.textContent = `“${ach.roast_quote}”`;
        card.appendChild(quoteEl);

        const timeRow = document.createElement('div');
        timeRow.className = 'ach-time';
        const left = document.createElement('span');
        left.textContent = `✅ 解锁于 ${formatDateTime(ach.unlocked_at)}`;
        const right = document.createElement('span');
        right.textContent = '点击编辑评语';
        timeRow.append(left, right);
        card.appendChild(timeRow);
      } else {
        const progRow = document.createElement('div');
        progRow.className = 'ach-prog-row';
        const bar = document.createElement('div');
        bar.className = 'progress-bar';
        const fill = document.createElement('div');
        fill.className = 'progress-fill';
        fill.style.width = `${progPct}%`;
        bar.appendChild(fill);
        const label = document.createElement('span');
        label.textContent = `${prog.current} / ${prog.target}`;
        progRow.append(bar, label);
        card.appendChild(progRow);
      }

      card.addEventListener('click', () => openAchievementModal(ach.id));
      grid.appendChild(card);
    }
  }

  function renderStats() {
    if (!stats) return;

    // Level breakdown
    const lvWrap = document.getElementById('level-breakdown');
    lvWrap.textContent = '';
    const totalHits = stats.totalHits || 0;
    const maxLv = Math.max(totalHits, 1);
    [1, 2, 3].forEach((lv) => {
      const cnt = (stats.lvCounts && stats.lvCounts[String(lv)]) || 0;
      const pct = Math.round((cnt / maxLv) * 100);
      const row = document.createElement('div');
      row.className = 'bar-row';

      const head = document.createElement('div');
      head.className = 'bar-row-head';
      const l = document.createElement('span');
      l.textContent = `${LEVEL_META[lv].label} (+${LEVEL_POINTS[lv]} 激情)`;
      const r = document.createElement('strong');
      r.textContent = `${cnt} 次 (${pct}%)`;
      head.append(l, r);

      const track = document.createElement('div');
      track.className = 'bar-track';
      const fill = document.createElement('div');
      fill.className = `bar-fill lv${lv}`;
      fill.style.width = `${pct}%`;
      track.appendChild(fill);

      row.append(head, track);
      lvWrap.appendChild(row);
    });

    // Language breakdown
    const langWrap = document.getElementById('lang-breakdown');
    langWrap.textContent = '';
    const zhHits = stats.zhHits || 0;
    const enHits = stats.enHits || 0;
    const langTotal = Math.max(zhHits + enHits, 1);
    const zhPct = Math.round((zhHits / langTotal) * 100);
    const enPct = (zhHits + enHits) > 0 ? 100 - zhPct : 0;

    const lHead = document.createElement('div');
    lHead.className = 'bar-row-head';
    const zhLabel = document.createElement('span');
    zhLabel.textContent = `中文国粹: ${zhHits} (${zhPct}%)`;
    const enLabel = document.createElement('span');
    enLabel.textContent = `英文问候: ${enHits} (${enPct}%)`;
    lHead.append(zhLabel, enLabel);

    const lBar = document.createElement('div');
    lBar.className = 'lang-bar';
    const zhBar = document.createElement('div');
    zhBar.className = 'lang-zh';
    zhBar.style.width = `${zhPct}%`;
    const enBar = document.createElement('div');
    enBar.className = 'lang-en';
    enBar.style.width = `${enPct}%`;
    lBar.append(zhBar, enBar);
    langWrap.append(lHead, lBar);

    // Top 10 words
    const topList = document.getElementById('top-words-list');
    topList.textContent = '';
    const entries = Array.isArray(stats.topWords) ? stats.topWords : [];

    if (entries.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'empty-state';
      empty.textContent = '暂无词频数据';
      topList.appendChild(empty);
    } else {
      const maxWord = Math.max(entries[0].count || 1, 1);
      entries.forEach((entry, idx) => {
        const pct = Math.round(((entry.count || 0) / maxWord) * 100);
        const row = document.createElement('div');
        row.className = 'bar-row';

        const head = document.createElement('div');
        head.className = 'bar-row-head';
        const l = document.createElement('span');
        l.textContent = `#${idx + 1} ${entry.word}`;
        const r = document.createElement('strong');
        r.textContent = `${entry.count} 次`;
        head.append(l, r);

        const track = document.createElement('div');
        track.className = 'bar-track';
        const fill = document.createElement('div');
        fill.className = 'bar-fill blue';
        fill.style.width = `${pct}%`;
        track.appendChild(fill);

        row.append(head, track);
        topList.appendChild(row);
      });
    }

    // 24-hour distribution chart
    const chart = document.getElementById('hourly-chart');
    chart.textContent = '';
    const hourly = Array.isArray(stats.hourlyCounts) && stats.hourlyCounts.length === 24
      ? stats.hourlyCounts
      : new Array(24).fill(0);
    const maxHour = Math.max(...hourly, 1);
    hourly.forEach((cnt, h) => {
      const col = document.createElement('div');
      col.className = 'hour-col';
      col.title = `${String(h).padStart(2, '0')}:00 - ${cnt} 次`;

      const bar = document.createElement('div');
      const hPct = cnt > 0 ? Math.max(8, Math.round((cnt / maxHour) * 100)) : 2;
      bar.className = `hour-bar ${cnt > 0 && cnt >= maxHour * 0.7 ? 'hot' : ''}`;
      bar.style.height = `${hPct}%`;

      const lbl = document.createElement('span');
      lbl.className = 'hour-label';
      lbl.textContent = h % 3 === 0 ? String(h) : '';

      col.append(bar, lbl);
      chart.appendChild(col);
    });

    // Lv.3 Grand Slam Checklist (driven directly by stats.activeGrandSlamLv3)
    const lv3Wrap = document.getElementById('lv3-checklist');
    lv3Wrap.textContent = '';
    const activeLv3 = Array.isArray(stats.activeGrandSlamLv3) ? stats.activeGrandSlamLv3 : [];
    const unlockedLv3 = stats.unlockedGrandSlamCount || 0;
    document.getElementById('lv3-checklist-progress').textContent = `${unlockedLv3} / ${activeLv3.length}`;

    const canonicalCounts = stats.canonicalCountsLower || {};
    activeLv3.forEach((canonicalWord) => {
      const count = canonicalCounts[String(canonicalWord).toLowerCase()] || 0;
      const chip = document.createElement('span');
      chip.className = `lv3-chip ${count > 0 ? 'hit' : ''}`;
      chip.textContent = count > 0 ? `☢️ ${canonicalWord} ×${count}` : canonicalWord;
      lv3Wrap.appendChild(chip);
    });
  }

  function renderSettingsControls() {
    if (!state || !state.settings) return;
    const s = state.settings;

    document.getElementById('toggle-monitoring').checked = Boolean(s.monitoringEnabled);
    document.getElementById('toggle-monitor-all-apps').checked = s.monitorAllApps !== false;
    document.getElementById('toggle-desktop-toast').checked = Boolean(s.desktopToastEnabled);
    document.getElementById('toggle-sound').checked = Boolean(s.soundEnabled);
    document.getElementById('toggle-privacy').checked = Boolean(s.privacyModeWordsOnly);
    document.getElementById('toggle-pinyin').checked = Boolean(s.enablePinyinFallback);
    document.getElementById('toggle-niubi').checked = Boolean(s.includeNiubi);
    document.getElementById('toggle-everyday-en').checked = Boolean(s.includeEverydayEnglishWords);
    document.getElementById('toggle-startup').checked = Boolean(s.launchAtStartup);

    document.querySelectorAll('.seg-btn').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.style === s.quoteStyle);
    });

    // Populate hotkey inputs only if not actively focused
    const hkToggle = document.getElementById('hk-toggle-monitor');
    const hkOpen = document.getElementById('hk-open-dashboard');
    const hkToast = document.getElementById('hk-test-toast');
    if (document.activeElement !== hkToggle) hkToggle.value = s.hotkeyToggleMonitor || '';
    if (document.activeElement !== hkOpen) hkOpen.value = s.hotkeyOpenDashboard || '';
    if (document.activeElement !== hkToast) hkToast.value = s.hotkeyTestToast || '';

    renderHotkeyStatuses();

    const dataDirHint = document.getElementById('data-dir-hint');
    dataDirHint.textContent = (status && status.dataDir)
      ? `本地数据目录：${status.dataDir}`
      : '本地数据目录：%LOCALAPPDATA%\\SwearAchievementTracker';
  }

  function renderHotkeyStatuses() {
    const hkStatus = (status && status.hotkeyStatus) || {};
    const fields = ['toggleMonitor', 'openDashboard', 'testToast'];
    fields.forEach((field) => {
      const el = document.getElementById(`hk-status-${field}`);
      if (!el) return;
      const code = hkStatus[field] || 'disabled';
      const meta = HOTKEY_STATUS_META[code] || { text: code, cls: 'disabled' };
      el.className = `hk-status ${meta.cls}`;
      el.textContent = meta.text;
    });
  }

  function renderAppWhitelist() {
    if (!state || !state.settings) return;
    const monitorAll = state.settings.monitorAllApps !== false;
    const modeHint = document.getElementById('app-mode-hint');
    if (modeHint) {
      modeHint.textContent = monitorAll
        ? '当前已开启「监听全部普通应用」：所有非拦截软件均会自动捕获；下方白名单仅在关闭上方开关切换为「仅白名单模式」后生效。'
        : '当前为「仅白名单模式」：只监听下方白名单内的应用进程；终端、密码管理器、密码框与本面板仍永久硬拦截。';
    }
    const allowed = Array.isArray(state.settings.allowedApps) ? state.settings.allowedApps : [];
    const allowedSet = new Set(allowed.map((a) => normalizeAppName(a)));
    const blocked = (status && Array.isArray(status.blockedApps)) ? status.blockedApps : [];
    const blockedSet = new Set(blocked.map((a) => normalizeAppName(a)));

    // Allowed chips
    const allowedWrap = document.getElementById('allowed-apps-chips');
    allowedWrap.textContent = '';
    if (allowed.length === 0) {
      const empty = document.createElement('span');
      empty.className = 'sub-text';
      empty.textContent = '当前白名单为空（所有外部应用均不会监听）';
      allowedWrap.appendChild(empty);
    } else {
      allowed.forEach((app) => {
        const chip = document.createElement('span');
        chip.className = 'app-chip';
        const txt = document.createElement('span');
        txt.textContent = app;

        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'chip-del';
        del.textContent = '✕';
        del.title = `移出白名单：${app}`;
        del.addEventListener('click', () => {
          const next = allowed.filter((x) => normalizeAppName(x) !== normalizeAppName(app));
          updateSettingsPatch({ allowedApps: next }).catch((err) => showWhitelistMessage(`❌ ${err.message}`));
        });

        chip.append(txt, del);
        allowedWrap.appendChild(chip);
      });
    }

    // Recent seen apps (one-click add)
    const recentWrap = document.getElementById('recent-apps-list');
    recentWrap.textContent = '';
    const recentApps = (status && Array.isArray(status.recentSeenApps)) ? status.recentSeenApps : [];
    if (recentApps.length === 0) {
      const empty = document.createElement('span');
      empty.className = 'sub-text';
      empty.textContent = '暂无最近切换记录，切换到其他应用后点击「刷新列表」即可一键添加。';
      recentWrap.appendChild(empty);
    } else {
      recentApps.forEach((rawApp) => {
        const app = normalizeAppName(rawApp);
        if (!app) return;

        const item = document.createElement('div');
        item.className = 'recent-app-item';

        const nameEl = document.createElement('span');
        nameEl.className = 'recent-app-name';
        nameEl.textContent = app;
        item.appendChild(nameEl);

        if (blockedSet.has(app)) {
          const tag = document.createElement('span');
          tag.className = 'badge';
          tag.textContent = '🔒 永久拦截';
          item.appendChild(tag);
        } else if (allowedSet.has(app)) {
          const tag = document.createElement('span');
          tag.className = 'badge';
          tag.textContent = '✅ 已在白名单';
          item.appendChild(tag);
        } else {
          const addBtn = document.createElement('button');
          addBtn.type = 'button';
          addBtn.className = 'btn btn-primary btn-sm';
          addBtn.textContent = '+ 加入白名单';
          addBtn.addEventListener('click', () => {
            const next = [...allowed, app];
            updateSettingsPatch({ allowedApps: next })
              .then(() => showWhitelistMessage(`✅ 已将 ${app} 加入监听白名单`))
              .catch((err) => showWhitelistMessage(`❌ ${err.message}`));
          });
          item.appendChild(addBtn);
        }

        recentWrap.appendChild(item);
      });
    }

    // Permanent blocklist chips (read-only)
    const blockedWrap = document.getElementById('blocked-apps-chips');
    blockedWrap.textContent = '';
    blocked.forEach((app) => {
      const chip = document.createElement('span');
      chip.className = 'app-chip blocked-chip';
      chip.textContent = app;
      blockedWrap.appendChild(chip);
    });
  }

  function showWhitelistMessage(msg) {
    const el = document.getElementById('app-whitelist-msg');
    if (!msg) {
      el.textContent = '';
      el.classList.add('hidden');
      return;
    }
    el.textContent = msg;
    el.classList.remove('hidden');
    clearTimeout(el._hideTimer);
    el._hideTimer = setTimeout(() => {
      el.classList.add('hidden');
    }, 3500);
  }

  function renderLexiconChips() {
    if (!rules || !state) return;
    const wrap = document.getElementById('lexicon-chips');
    wrap.textContent = '';

    const customList = (state.customLexicon || []).map((w) => Object.assign({}, w, { _isCustom: true }));
    const customWordsLower = new Set(customList.map((w) => String(w.word || '').toLowerCase()));
    const builtinList = (rules.lexicon || [])
      .filter((w) => !customWordsLower.has(String(w.word || '').toLowerCase()))
      .map((w) => Object.assign({}, w, { _isCustom: false }));

    const allItems = [...customList, ...builtinList];
    const items = allItems.filter((w) => {
      if (activeLexFilter === 'all') return true;
      if (activeLexFilter === 'custom') return w._isCustom;
      return String(w.level) === String(activeLexFilter);
    });

    if (items.length === 0) {
      const empty = document.createElement('span');
      empty.className = 'sub-text';
      empty.textContent = activeLexFilter === 'custom' ? '暂无自定义词汇，可在上方添加。' : '当前筛选下无词汇。';
      wrap.appendChild(empty);
      return;
    }

    const s = state.settings || {};
    items.forEach((item) => {
      const chip = document.createElement('span');
      const isDisabledNiubi = item.word === '牛逼' && !s.includeNiubi;
      const isDisabledEveryday = Boolean(item.everydayAmbiguous) && !s.includeEverydayEnglishWords;
      const isDisabled = isDisabledNiubi || isDisabledEveryday;

      chip.className = `word-chip lv${item.level} ${item._isCustom ? 'custom-word' : 'builtin-word'} ${isDisabled ? 'disabled-word' : ''}`;

      if (item._isCustom) {
        const origin = document.createElement('span');
        origin.className = 'chip-origin';
        origin.textContent = '自定义';
        chip.appendChild(origin);
      }

      const text = document.createElement('span');
      text.textContent = `${item.word} (Lv.${item.level}${item.anatomy ? '·部位' : ''})`;
      chip.appendChild(text);

      if (item._isCustom) {
        const del = document.createElement('button');
        del.type = 'button';
        del.className = 'chip-del';
        del.textContent = '✕';
        del.title = `删除自定义词「${item.word}」`;
        del.addEventListener('click', () => {
          apiFetch('/api/lexicon/delete', { method: 'POST', json: { word: item.word } })
            .then((res) => {
              if (res && Array.isArray(res.customLexicon)) {
                state.customLexicon = res.customLexicon;
                renderLexiconChips();
                renderQuickButtons();
              }
            })
            .catch((err) => showSubmitNotice(`❌ 删除词汇失败：${err.message}`));
        });
        chip.appendChild(del);
      }

      wrap.appendChild(chip);
    });
  }

  function renderQuoteEditor() {
    if (!state) return;
    const list = document.getElementById('quote-editor-list');
    list.textContent = '';

    const customQuotes = (state.settings && state.settings.customQuotes) || {};
    for (const ach of (state.achievements || [])) {
      const def = achDefMap.get(ach.id);
      const row = document.createElement('div');
      row.className = 'quote-editor-row';

      const head = document.createElement('div');
      head.className = 'quote-editor-head';
      const title = document.createElement('span');
      title.textContent = `${def ? def.icon : '🏆'} ${ach.name}（${ach.category}）`;
      const isCustom = Boolean(customQuotes[ach.id]);
      const tag = document.createElement('span');
      tag.className = 'badge';
      tag.textContent = isCustom ? '已自定义' : '预设';
      head.append(title, tag);

      const controls = document.createElement('div');
      controls.className = 'quote-editor-controls';

      const input = document.createElement('input');
      input.type = 'text';
      input.className = 'text-input';
      input.value = ach.roast_quote || '';

      const saveBtn = document.createElement('button');
      saveBtn.type = 'button';
      saveBtn.className = 'btn btn-secondary btn-sm';
      saveBtn.textContent = '保存';
      saveBtn.addEventListener('click', () => {
        const val = input.value.trim();
        apiFetch('/api/quotes/update', { method: 'POST', json: { id: ach.id, quote: val } })
          .then((res) => {
            if (res && Array.isArray(res.achievements)) {
              state.achievements = res.achievements;
            }
            if (val) state.settings.customQuotes[ach.id] = val;
            else delete state.settings.customQuotes[ach.id];
            renderAchievementsWall();
            renderQuoteEditor();
          })
          .catch((err) => setConnectionBanner(`保存评语失败：${err.message}`));
      });

      const resetBtn = document.createElement('button');
      resetBtn.type = 'button';
      resetBtn.className = 'btn btn-ghost btn-sm';
      resetBtn.textContent = '恢复';
      resetBtn.addEventListener('click', () => {
        apiFetch('/api/quotes/update', { method: 'POST', json: { id: ach.id, quote: '' } })
          .then((res) => {
            if (res && Array.isArray(res.achievements)) {
              state.achievements = res.achievements;
            }
            delete state.settings.customQuotes[ach.id];
            renderAchievementsWall();
            renderQuoteEditor();
          })
          .catch((err) => setConnectionBanner(`恢复评语失败：${err.message}`));
      });

      controls.append(input, saveBtn, resetBtn);
      row.append(head, controls);
      list.appendChild(row);
    }
  }

  function renderAll() {
    if (!state || !stats || !rules) return;
    renderHeader();
    renderMonitorStatus();
    renderQuickButtons();
    renderRecentLogs();
    renderAchievementsWall();
    renderStats();
    renderSettingsControls();
    renderAppWhitelist();
    renderLexiconChips();
    renderQuoteEditor();
  }

  /* ---- Modals ---- */
  function openAchievementModal(achId) {
    if (!state) return;
    const ach = (state.achievements || []).find((a) => a.id === achId);
    const def = achDefMap.get(achId);
    if (!ach) return;
    editingAchId = achId;

    document.getElementById('modal-ach-icon').textContent = ach.unlocked ? (def ? def.icon : '🏆') : '🔒';
    document.getElementById('modal-ach-cat').textContent = ach.category;
    document.getElementById('modal-ach-title').textContent = ach.name;
    document.getElementById('modal-ach-desc').textContent = ach.desc;
    document.getElementById('modal-ach-status').textContent = ach.unlocked
      ? `✅ 已解锁 · ${formatDateTime(ach.unlocked_at)}`
      : '🔒 尚未解锁（可提前自定义或预览评语）';
    document.getElementById('modal-ach-quote').textContent = `“${ach.roast_quote || ''}”`;
    document.getElementById('modal-quote-input').value = ach.roast_quote || '';

    document.getElementById('achievement-modal').classList.remove('hidden');
  }

  function closeAchievementModal() {
    editingAchId = null;
    document.getElementById('achievement-modal').classList.add('hidden');
  }

  function openConfirmModal(title, message, onConfirm) {
    document.getElementById('confirm-title').textContent = title;
    document.getElementById('confirm-message').textContent = message;
    confirmCallback = onConfirm;
    document.getElementById('confirm-modal').classList.remove('hidden');
  }

  function closeConfirmModal() {
    confirmCallback = null;
    document.getElementById('confirm-modal').classList.add('hidden');
  }

  /* ---- Event Bindings ---- */
  function bindEvents() {
    // Navigation tabs
    document.querySelectorAll('.nav-tab').forEach((tab) => {
      tab.addEventListener('click', () => {
        const target = tab.dataset.tab;
        document.querySelectorAll('.nav-tab').forEach((t) => {
          const active = t === tab;
          t.classList.toggle('active', active);
          t.setAttribute('aria-selected', String(active));
        });
        document.querySelectorAll('.tab-panel').forEach((p) => {
          p.classList.toggle('active', p.id === `tab-${target}`);
        });
        if (target === 'settings' || target === 'console') {
          refreshStatusOnly();
        }
      });
    });

    // Swear input submit
    const swearForm = document.getElementById('swear-form');
    const swearInput = document.getElementById('swear-input');

    swearForm.addEventListener('submit', async (e) => {
      e.preventDefault();
      const val = swearInput.value;
      const ok = await submitText(val, 'web_typing');
      if (ok) {
        swearInput.value = '';
      }
    });

    // In-page shortcuts: Alt+1..6 anywhere, Ctrl+1..6 when not typing in form fields
    document.addEventListener('keydown', (e) => {
      if (e.key < '1' || e.key > '6') return;
      const idx = Number(e.key) - 1;
      const isAlt = e.altKey && !e.ctrlKey && !e.metaKey;
      const isCtrl = e.ctrlKey && !e.altKey && !e.metaKey;
      if (!isAlt && !isCtrl) return;

      const tag = document.activeElement && document.activeElement.tagName;
      if (isCtrl && (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT')) return;
      if (document.activeElement && document.activeElement.classList.contains('hotkey-input')) return;

      const word = QUICK_BUTTON_WORDS[idx];
      if (word) {
        e.preventDefault();
        submitText(word, 'hotkey');
      }
    });

    // Header & status bar monitor toggle
    document.getElementById('btn-monitor-header').addEventListener('click', () => {
      toggleMonitoring().catch((err) => setConnectionBanner(`切换监听失败：${err.message}`));
    });
    document.getElementById('btn-monitor-toggle').addEventListener('click', () => {
      toggleMonitoring().catch((err) => setConnectionBanner(`切换监听失败：${err.message}`));
    });
    document.getElementById('btn-refresh-status').addEventListener('click', () => {
      refreshStatusOnly();
    });

    // Header sound mute toggle
    document.getElementById('btn-sound-toggle').addEventListener('click', () => {
      if (!state || !state.settings) return;
      updateSettingsPatch({ soundEnabled: !state.settings.soundEnabled })
        .catch((err) => setConnectionBanner(`更新音效设置失败：${err.message}`));
    });

    // Settings switches
    document.getElementById('toggle-monitoring').addEventListener('change', (e) => {
      toggleMonitoring(e.target.checked).catch((err) => setConnectionBanner(`切换监听失败：${err.message}`));
    });

    const boolSwitchMap = [
      ['toggle-monitor-all-apps', 'monitorAllApps'],
      ['toggle-desktop-toast', 'desktopToastEnabled'],
      ['toggle-sound', 'soundEnabled'],
      ['toggle-privacy', 'privacyModeWordsOnly'],
      ['toggle-pinyin', 'enablePinyinFallback'],
      ['toggle-niubi', 'includeNiubi'],
      ['toggle-everyday-en', 'includeEverydayEnglishWords'],
      ['toggle-startup', 'launchAtStartup']
    ];
    boolSwitchMap.forEach(([elId, key]) => {
      document.getElementById(elId).addEventListener('change', (e) => {
        const patch = {};
        patch[key] = e.target.checked;
        updateSettingsPatch(patch).catch((err) => setConnectionBanner(`保存设置失败：${err.message}`));
      });
    });

    // Quote style segmented switcher
    document.querySelectorAll('.seg-btn').forEach((btn) => {
      btn.addEventListener('click', () => {
        const style = btn.dataset.style === 'gentle' ? 'gentle' : 'sarcastic';
        updateSettingsPatch({ quoteStyle: style })
          .catch((err) => setConnectionBanner(`切换评语风格失败：${err.message}`));
      });
    });

    // Test Steam Toast
    document.getElementById('btn-test-toast').addEventListener('click', () => {
      apiFetch('/api/toast/test', { method: 'POST' })
        .then(() => {
          if (state && state.settings && !state.settings.desktopToastEnabled) {
            const list = state.achievements || [];
            const sample = list[Math.floor(Math.random() * Math.max(list.length, 1))] || {
              id: 'test_toast',
              name: '情绪稳定（测试弹窗）',
              desc: '页内测试演示',
              roast_quote: '桌面悬浮窗已关闭，已为您在页内预览成就弹窗。'
            };
            enqueueAchievementToast(Object.assign({}, sample, { unlocked_at: new Date().toISOString() }), true);
          }
        })
        .catch((err) => setConnectionBanner(`触发测试弹窗失败：${err.message}`));
    });

    // App whitelist management
    document.getElementById('add-app-form').addEventListener('submit', (e) => {
      e.preventDefault();
      if (!state || !state.settings) return;
      const input = document.getElementById('new-app-name');
      const app = normalizeAppName(input.value);
      if (!app) return;

      const blocked = (status && Array.isArray(status.blockedApps)) ? status.blockedApps : [];
      if (blocked.some((b) => normalizeAppName(b) === app)) {
        showWhitelistMessage(`🔒 「${app}」属于终端或密码管理器永久安全拦截列表，禁止加入监听白名单。`);
        return;
      }

      const current = Array.isArray(state.settings.allowedApps) ? state.settings.allowedApps : [];
      if (current.some((a) => normalizeAppName(a) === app)) {
        showWhitelistMessage(`「${app}」已在白名单中。`);
        input.value = '';
        return;
      }

      updateSettingsPatch({ allowedApps: [...current, app] })
        .then(() => {
          input.value = '';
          showWhitelistMessage(`✅ 已将「${app}」加入监听白名单。`);
        })
        .catch((err) => showWhitelistMessage(`❌ 添加失败：${err.message}`));
    });

    document.getElementById('btn-reset-apps').addEventListener('click', () => {
      openConfirmModal('恢复默认应用白名单', '确定将应用白名单恢复为默认的 25 个常用聊天、浏览器与编辑器吗？', () => {
        updateSettingsPatch({ allowedApps: DEFAULT_ALLOWED_APPS.slice() })
          .then(() => showWhitelistMessage('✅ 已恢复默认应用白名单。'))
          .catch((err) => showWhitelistMessage(`❌ 恢复失败：${err.message}`));
      });
    });

    document.getElementById('btn-refresh-recent-apps').addEventListener('click', () => {
      refreshStatusOnly();
    });

    // Global hotkey recorder & save
    document.querySelectorAll('.hotkey-input').forEach((inp) => {
      inp.addEventListener('focus', () => inp.classList.add('recording'));
      inp.addEventListener('blur', () => inp.classList.remove('recording'));
      inp.addEventListener('keydown', (e) => {
        if (e.key === 'Tab' || e.key === 'Escape') return;
        if (!e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && (e.key === 'Backspace' || e.key === 'Delete')) {
          e.preventDefault();
          inp.value = '';
          return;
        }
        const spec = mapKeyEventToHotkeySpec(e);
        if (spec) {
          e.preventDefault();
          inp.value = spec;
        }
      });
    });

    document.querySelectorAll('.hk-clear-btn').forEach((btn) => {
      btn.addEventListener('click', () => {
        const targetId = btn.dataset.target;
        const inp = targetId ? document.getElementById(targetId) : null;
        if (inp) inp.value = '';
      });
    });

    document.getElementById('hotkey-form').addEventListener('submit', (e) => {
      e.preventDefault();
      const feedback = document.getElementById('hotkey-feedback');
      const patch = {
        hotkeyToggleMonitor: document.getElementById('hk-toggle-monitor').value.trim(),
        hotkeyOpenDashboard: document.getElementById('hk-open-dashboard').value.trim(),
        hotkeyTestToast: document.getElementById('hk-test-toast').value.trim()
      };
      updateSettingsPatch(patch)
        .then((res) => {
          const hs = (res && res.status && res.status.hotkeyStatus) || {};
          const bad = Object.values(hs).some((v) => v === 'conflict' || v === 'invalid');
          feedback.textContent = bad
            ? '⚠️ 已保存，但存在热键冲突或格式无效，请检查右侧状态徽章。'
            : '✅ 全局热键已保存并生效。';
        })
        .catch((err) => {
          feedback.textContent = `❌ 保存热键失败：${err.message}`;
        });
    });

    document.getElementById('btn-reset-hotkeys').addEventListener('click', () => {
      const feedback = document.getElementById('hotkey-feedback');
      updateSettingsPatch({
        hotkeyToggleMonitor: 'Ctrl+Alt+P',
        hotkeyOpenDashboard: 'Ctrl+Alt+O',
        hotkeyTestToast: ''
      })
        .then(() => {
          feedback.textContent = '✅ 已恢复默认热键（Ctrl+Alt+P / Ctrl+Alt+O）。';
        })
        .catch((err) => {
          feedback.textContent = `❌ 恢复失败：${err.message}`;
        });
    });

    // Achievement wall filters
    document.getElementById('ach-filters').addEventListener('click', (e) => {
      const btn = e.target.closest('.pill');
      if (!btn) return;
      activeAchFilter = btn.dataset.filter;
      document.querySelectorAll('#ach-filters .pill').forEach((p) => {
        p.classList.toggle('active', p === btn);
      });
      renderAchievementsWall();
    });

    // Lexicon filters
    document.getElementById('lexicon-filters').addEventListener('click', (e) => {
      const btn = e.target.closest('.pill');
      if (!btn) return;
      activeLexFilter = btn.dataset.lv;
      document.querySelectorAll('#lexicon-filters .pill').forEach((p) => {
        p.classList.toggle('active', p === btn);
      });
      renderLexiconChips();
    });

    // Add custom word
    document.getElementById('add-word-form').addEventListener('submit', (e) => {
      e.preventDefault();
      const wordInput = document.getElementById('new-word-text');
      const word = wordInput.value.trim();
      if (!word) return;
      const level = Number(document.getElementById('new-word-level').value) || 2;
      const lang = document.getElementById('new-word-lang').value === 'en' ? 'en' : 'zh';
      const anatomy = document.getElementById('new-word-anatomy').checked;

      apiFetch('/api/lexicon/add', {
        method: 'POST',
        json: { word, level, lang, anatomy }
      })
        .then((res) => {
          if (res && Array.isArray(res.customLexicon)) {
            state.customLexicon = res.customLexicon;
          }
          wordInput.value = '';
          document.getElementById('new-word-anatomy').checked = false;
          renderLexiconChips();
          renderQuickButtons();
        })
        .catch((err) => setConnectionBanner(`添加自定义词失败：${err.message}`));
    });

    // Clear custom lexicon
    document.getElementById('btn-reset-lexicon').addEventListener('click', () => {
      openConfirmModal('清空自定义词库', '确定清空所有自定义添加的词汇吗？（内置词库、历史记录与成就均不受影响）', () => {
        apiFetch('/api/lexicon/reset', { method: 'POST' })
          .then((res) => {
            state.customLexicon = (res && Array.isArray(res.customLexicon)) ? res.customLexicon : [];
            renderLexiconChips();
            renderQuickButtons();
          })
          .catch((err) => setConnectionBanner(`清空自定义词库失败：${err.message}`));
      });
    });

    // Reset all quotes
    document.getElementById('btn-reset-quotes').addEventListener('click', () => {
      openConfirmModal('恢复全部预设评语', '确定清除所有自定义成就评语并恢复为当前风格的预设台词吗？', () => {
        apiFetch('/api/quotes/update', { method: 'POST', json: { resetAll: true } })
          .then((res) => {
            if (res && Array.isArray(res.achievements)) {
              state.achievements = res.achievements;
            }
            if (state && state.settings) state.settings.customQuotes = {};
            renderAchievementsWall();
            renderQuoteEditor();
          })
          .catch((err) => setConnectionBanner(`恢复评语失败：${err.message}`));
      });
    });

    // Export JSON backup
    document.getElementById('btn-export-json').addEventListener('click', async () => {
      const statusEl = document.getElementById('backup-status');
      try {
        const res = await apiFetch('/api/export', { rawResponse: true });
        const blob = await res.blob();
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `swear-tracker-backup-${getLocalDateKey(Date.now())}.json`;
        a.click();
        URL.revokeObjectURL(url);
        statusEl.textContent = '✅ 已导出后端完整 JSON 备份文件。';
      } catch (err) {
        statusEl.textContent = `❌ 导出失败：${err.message}`;
      }
    });

    // Import JSON backup
    document.getElementById('input-import-json').addEventListener('change', (e) => {
      const file = e.target.files && e.target.files[0];
      if (!file) return;
      const statusEl = document.getElementById('backup-status');
      const reader = new FileReader();
      reader.onload = async () => {
        try {
          const rawText = String(reader.result || '');
          JSON.parse(rawText); // validate JSON syntax before sending
          await apiFetch('/api/import', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json; charset=utf-8' },
            body: rawText
          });
          await loadBootstrap();
          statusEl.textContent = '✅ 备份导入成功并已同步至本地数据文件！';
        } catch (err) {
          statusEl.textContent = `❌ 导入失败：${err.message}`;
        }
      };
      reader.readAsText(file);
      e.target.value = '';
    });

    // Clear today's logs
    document.getElementById('btn-clear-logs').addEventListener('click', () => {
      openConfirmModal('清空今日记录', '确定删除今天的所有吐槽记录吗？（已解锁的成就将保留）', () => {
        apiFetch('/api/reset', { method: 'POST', json: { scope: 'today' } })
          .then(() => loadBootstrap())
          .then(() => {
            document.getElementById('backup-status').textContent = '✅ 已清空今日记录。';
          })
          .catch((err) => {
            document.getElementById('backup-status').textContent = `❌ 操作失败：${err.message}`;
          });
      });
    });

    // Full reset
    document.getElementById('btn-full-reset').addEventListener('click', () => {
      openConfirmModal('清空全部数据', '确定清空所有吐槽记录、统计与已解锁成就吗？此操作不可撤销（建议先导出 JSON 备份）。', () => {
        apiFetch('/api/reset', { method: 'POST', json: { scope: 'all' } })
          .then(() => loadBootstrap())
          .then(() => {
            document.getElementById('backup-status').textContent = '✅ 已清空全部记录与成就。';
          })
          .catch((err) => {
            document.getElementById('backup-status').textContent = `❌ 操作失败：${err.message}`;
          });
      });
    });

    // Achievement Modal controls
    document.getElementById('modal-ach-close').addEventListener('click', closeAchievementModal);
    document.getElementById('achievement-modal').addEventListener('click', (e) => {
      if (e.target.id === 'achievement-modal') closeAchievementModal();
    });
    document.getElementById('modal-quote-save').addEventListener('click', () => {
      if (!editingAchId) return;
      const targetId = editingAchId;
      const val = document.getElementById('modal-quote-input').value.trim();
      apiFetch('/api/quotes/update', { method: 'POST', json: { id: targetId, quote: val } })
        .then((res) => {
          if (res && Array.isArray(res.achievements)) {
            state.achievements = res.achievements;
          }
          if (val) state.settings.customQuotes[targetId] = val;
          else delete state.settings.customQuotes[targetId];
          renderAchievementsWall();
          renderQuoteEditor();
          openAchievementModal(targetId);
        })
        .catch((err) => setConnectionBanner(`保存评语失败：${err.message}`));
    });
    document.getElementById('modal-quote-reset').addEventListener('click', () => {
      if (!editingAchId) return;
      const targetId = editingAchId;
      apiFetch('/api/quotes/update', { method: 'POST', json: { id: targetId, quote: '' } })
        .then((res) => {
          if (res && Array.isArray(res.achievements)) {
            state.achievements = res.achievements;
          }
          delete state.settings.customQuotes[targetId];
          renderAchievementsWall();
          renderQuoteEditor();
          openAchievementModal(targetId);
        })
        .catch((err) => setConnectionBanner(`恢复评语失败：${err.message}`));
    });

    // Confirm Modal controls
    document.getElementById('confirm-cancel').addEventListener('click', closeConfirmModal);
    document.getElementById('confirm-ok').addEventListener('click', () => {
      const cb = confirmCallback;
      closeConfirmModal();
      if (cb) cb();
    });
    document.getElementById('confirm-modal').addEventListener('click', (e) => {
      if (e.target.id === 'confirm-modal') closeConfirmModal();
    });

    // Visibility resume refresh
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible' && authToken) {
        refreshStatusOnly();
      }
    });
  }

  /* ---- Boot ---- */
  document.addEventListener('DOMContentLoaded', async () => {
    cleanupLegacyServiceWorkers();
    bindEvents();

    authToken = readAuthToken();
    if (!authToken) {
      setSseBadge('offline');
      setConnectionBanner(
        '未检测到本地服务会话令牌：请先运行 SwearTrackerHelper.exe，并通过 http://127.0.0.1:18427/ 打开本页面（不要直接双击打开 index.html）。'
      );
      return;
    }

    try {
      await loadBootstrap();
      connectSse();
      statusPollTimer = setInterval(() => {
        if (document.visibilityState === 'visible' && !reloadingForAuth) {
          refreshStatusOnly();
        }
      }, 2000);
    } catch (err) {
      if (!reloadingForAuth) {
        setSseBadge('offline');
        setConnectionBanner(`初始化加载失败：${err.message}（请确认 SwearTrackerHelper.exe 正在运行）`);
      }
    }
  });
}
