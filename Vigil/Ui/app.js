'use strict';

/*
 * The settings window. The app (MainForm.cs) owns the settings: this page shows them, sends every change as a
 * message, and redraws from the settings the app sends back. Nothing is stored here.
 *
 * Every text comes from the app's i18n\<language>.json, sent with init as strings, and is looked up with t(key).
 *
 * App -> page: init {lang, strings, ...}, settings, status {state, key, detail}, frame, cityResults,
 *              system {autostart, admin, elevated, allUsers},
 *              update {version, current, notes, hasPage, installing, failure}, gameApps {apps: [{id, name, seen}], now}
 * Page -> app: ready, set {key, value}, searchCity {id, name}, autostart {value}, admin {value}, diagnostics,
 *              hold {view}, screen {on}, update {action: install | page}
 */

const host = window.chrome && window.chrome.webview;
const send = message => host && host.postMessage(message);
const $ = id => document.getElementById(id);

let model = null;     // the init message: themes, fonts, views, cities, limits, the language and its texts
let settings = null;  // the latest settings from the app
let strings = {};     // the window's texts in the user's language, English where a translation lacks one

/** A text by its key, with "{name}" filled in from vars. A missing key shows as itself, which is easy to spot. */
function t(key, vars) {
  const text = strings[key];
  if (text === undefined) return key;
  return vars ? text.replace(/\{(\w+)\}/g, (all, name) => (name in vars ? String(vars[name]) : all)) : text;
}

/** Like t, for a text with a node in it: "{city}" becomes the element given for city. */
function tNodes(key, nodes) {
  return (strings[key] ?? key).split(/(\{\w+\})/).filter(Boolean)
    .map(part => { const name = /^\{(\w+)\}$/.exec(part); return name && nodes[name[1]] ? nodes[name[1]] : part; });
}

/** The page's own texts, once: data-i18n for an element's text, data-i18n-attr="attribute=key;..." for attributes. */
function translatePage() {
  document.documentElement.lang = model.lang || 'en';
  for (const node of document.querySelectorAll('[data-i18n]')) node.textContent = t(node.dataset.i18n);
  for (const node of document.querySelectorAll('[data-i18n-attr]')) {
    for (const pair of node.dataset.i18nAttr.split(';')) {
      const [attribute, key] = pair.split('=');
      node.setAttribute(attribute, t(key));
    }
  }
  delete document.body.dataset.loading;
}

host && host.addEventListener('message', event => receive(event.data));
document.addEventListener('DOMContentLoaded', () => send({ type: 'ready' }));

function receive(message) {
  switch (message.type) {
    case 'init':
      model = message;
      settings = message.settings;
      strings = message.strings || {};
      translatePage();
      build();
      sync();
      syncSystem(message.system);
      break;
    case 'settings':
      settings = message.settings;
      sync();
      break;
    case 'status':
      showStatus(message.state, t(`status.${message.key}`, { detail: message.detail }), message.key);
      break;
    case 'frame':
      $('preview').src = message.png;
      showControls(message);
      break;
    case 'cityResults':
      showCityResults(message);
      break;
    case 'system':
      syncSystem(message);
      break;
    case 'diagnostics':
      showCopied(message.copied);
      break;
    case 'cpuTemp':
      showCpuHint(message);
      break;
    case 'update':
      showUpdate(message);
      break;
    case 'cameraSeen':
      model.cameraSeen = message.value;
      syncCapture();
      break;
    case 'history':
      showHistory(message);
      break;
    case 'drives':
      showDrives(message);
      break;
    case 'summaryThumb':
      $('summary-thumb').src = message.image;
      // The last real game (with its app, once Vigil knew it), or the sample until there is one.
      $('summary-hint').textContent = !message.last ? t('games.previewHint')
        : message.lastApp ? t('games.lastGameApp', { app: message.lastApp, date: message.last })
        : t('games.lastGame', { date: message.last });
      $('summary-replay').hidden = !message.last;
      break;
    case 'gameApps':
      gameApps = message;
      syncGameApps();
      break;
    case 'busy':
      busyInfo = message;
      syncBusy();
      break;
    case 'designThumbs':
      for (const thumb of message.thumbs) {
        const img = document.querySelector('img[data-design="' + thumb.id + '"]');
        if (img) img.src = thumb.image;
      }
      break;
  }
}

/* ------------------------------ update banner ------------------------------ */

let updateLater = '';    // the version put off with Later: hidden until the window opens again
let updateBound = false;

/** The banner for a newer version: {version, current, notes, hasPage, installing, failure}. No version, no banner. */
function showUpdate(info) {
  const banner = $('update');
  if (!updateBound) {
    updateBound = true;
    $('update-install').addEventListener('click', () => send({ type: 'update', action: 'install' }));
    $('update-page').addEventListener('click', () => send({ type: 'update', action: 'page' }));
    $('update-later').addEventListener('click', () => {
      updateLater = banner.dataset.version || '';
      banner.hidden = true;
    });
  }
  banner.hidden = !info.version || (info.version === updateLater && !info.installing);
  if (banner.hidden) return;
  banner.dataset.version = info.version;

  $('update-title').textContent = t('update.available', { version: info.version });
  const desc = $('update-desc');
  desc.dataset.state = info.failure ? 'failed' : '';
  desc.textContent = info.installing
    ? t('update.downloading')
    : info.failure
      ? t('update.failed', { error: info.failure })
      : t('update.current', { version: info.current });
  const install = $('update-install');
  install.disabled = info.installing;
  install.textContent = t(info.installing ? 'update.installing' : info.failure ? 'update.retry' : 'update.install');
  $('update-later').hidden = info.installing;

  const notes = $('update-notes');
  notes.hidden = !info.notes;
  if (notes.dataset.version !== info.version) {
    notes.dataset.version = info.version;
    $('update-notes-body').replaceChildren(...markdown(info.notes || ''));
  }
  $('update-page').hidden = !info.hasPage;
}

/**
 * The little of Markdown release notes use: headings, lists, paragraphs, **bold**, `code` and [links](...), the
 * links as their text only. Everything becomes text nodes and a few plain elements: nothing from the notes is
 * ever read as HTML.
 */
function markdown(text) {
  const blocks = [];
  let list = null;
  let paragraph = [];
  const endParagraph = () => {
    if (paragraph.length) blocks.push(el('p', {}, inline(paragraph.join(' '))));
    paragraph = [];
  };
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    const heading = /^#{1,6}\s+(.*)$/.exec(line);
    const item = /^[-*+]\s+(.*)$/.exec(line);
    if (item) {
      endParagraph();
      if (!list) blocks.push(list = el('ul'));
      list.append(el('li', {}, inline(item[1])));
      continue;
    }
    if (!line || heading) {
      endParagraph();
      list = null;
      if (heading) blocks.push(el('p', { class: 'notes-heading' }, inline(heading[1])));
      continue;
    }
    if (list && /^\s{2,}\S/.test(raw)) {
      // A list item that goes on over the next line.
      list.lastChild.append(' ', ...inline(line));
      continue;
    }
    list = null;
    paragraph.push(line);
  }
  endParagraph();
  return blocks;
}

function inline(text) {
  const nodes = [];
  const pattern = /\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\([^)]*\)/g;
  // Single *emphasis* or _emphasis_: the words without the marks.
  const plain = s => document.createTextNode(s.replace(/(^|[\s(])[*_](\S(?:.*?\S)?)[*_](?=[\s).,:;!?]|$)/g, '$1$2'));
  let last = 0;
  let match;
  while ((match = pattern.exec(text))) {
    if (match.index > last) nodes.push(plain(text.slice(last, match.index)));
    if (match[1] !== undefined) nodes.push(el('strong', {}, [plain(match[1])]));
    else if (match[2] !== undefined) nodes.push(el('code', { text: match[2] }));
    else nodes.push(plain(match[3]));
    last = pattern.lastIndex;
  }
  if (last < text.length) nodes.push(plain(text.slice(last)));
  return nodes;
}

/* ------------------------------ CPU temperature guide ------------------------------ */

/** The guide's states, each with a title and a text under cpu.<state>. in the texts. */
const cpuHints = new Set(['off', 'denied', 'driver', 'unsupported']);

let lastCpuHint = '';
function showCpuHint(info) {
  const show = cpuHints.has(info.state) && info.wanted && !info.dismissed;
  $('cpu-hint').hidden = !show;
  if (!show) return;
  // Redraw only when something changed, so a button never moves under the pointer.
  const key = JSON.stringify(info);
  if (key === lastCpuHint) return;
  lastCpuHint = key;

  $('cpu-hint-title').textContent = t(`cpu.${info.state}.title`);
  $('cpu-hint-desc').textContent = t(`cpu.${info.state}.desc`);
  const steps = $('cpu-hint-steps');
  steps.replaceChildren();
  if (info.state === 'off' || info.state === 'driver') {
    steps.append(
      el('li', { 'data-done': String(info.admin), text: t('cpu.stepMode') }),
      el('li', { 'data-done': String(info.pawnio), text: t('cpu.stepDriver') }));
  }

  const action = (label, name) => {
    const button = el('button', { class: 'button', type: 'button', text: label });
    button.addEventListener('click', () => send({ type: 'cpuTemp', action: name }));
    return button;
  };
  const actions = $('cpu-hint-actions');
  actions.replaceChildren();
  if (info.state === 'off' && !info.admin) actions.append(action(t('cpu.turnOn'), 'admin'));
  if (info.state === 'denied') actions.append(action(t('cpu.retry'), 'admin'));
  if (!info.pawnio && info.state !== 'denied') actions.append(action(t('cpu.getPawnio'), 'pawnio'));
  if (info.state === 'driver' || info.state === 'unsupported') actions.append(action(t('cpu.check'), 'recheck'));
  const later = el('button', { class: 'link', type: 'button', text: t('cpu.notNow') });
  later.addEventListener('click', () => send({ type: 'cpuTemp', action: 'dismiss' }));
  actions.append(later);
}

let copiedTimer = null;
function showCopied(copied) {
  const button = $('diagnostics');
  button.textContent = t(copied ? 'system.copied' : 'system.copyRetry');
  button.dataset.state = copied ? 'done' : 'failed';
  $('diagnostics-result').textContent = t(copied ? 'system.copiedDone' : 'system.copyFailed');
  clearTimeout(copiedTimer);
  copiedTimer = setTimeout(() => {
    button.textContent = t('system.copy');
    delete button.dataset.state;
  }, 2000);
}

function set(key, value) {
  settings[key] = value;
  send({ type: 'set', key, value });
}

/* ------------------------------ helpers ------------------------------ */

function el(tag, props = {}, children = []) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key === 'style') Object.assign(node.style, value);
    else if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
    else node.setAttribute(key, value);
  }
  for (const child of children) node.append(child);
  return node;
}

/**
 * A row of role="radio" buttons with one tab stop and arrow-key navigation (WAI-ARIA radio group pattern).
 * Returns a function that marks the selected value.
 */
function radioGroup(container, options, onPick, render) {
  container.replaceChildren();
  const buttons = options.map((option, index) => {
    const button = el('button', { role: 'radio', 'aria-checked': 'false', tabindex: '-1' });
    render(button, option);
    button.addEventListener('click', () => onPick(option.value));
    button.addEventListener('keydown', event => {
      const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
      if (!step) return;
      event.preventDefault();
      const next = buttons[(index + step + buttons.length) % buttons.length];
      next.focus();
      next.click();
    });
    container.append(button);
    return button;
  });
  return selected => {
    buttons.forEach((button, index) => {
      const on = options[index].value === selected;
      button.setAttribute('aria-checked', String(on));
      button.tabIndex = on ? 0 : -1;
    });
  };
}

function bindSwitch(button, onToggle) {
  button.addEventListener('click', () => onToggle(button.getAttribute('aria-checked') !== 'true'));
}

function setSwitch(button, on) {
  button.setAttribute('aria-checked', String(!!on));
}

/* ------------------------------ build ------------------------------ */

let markSeconds, markTheme, markFont, markLock, markGame, markSummarySeconds, markSummaryMinutes;
const viewSwitches = new Map();
const worldSelects = [];
const summarySelects = [];

function build() {
  // Views
  const views = $('views');
  views.replaceChildren();
  for (const view of model.views) {
    const name = t(`view.${view.id}.name`);
    const sw = el('button', { class: 'switch', role: 'switch', 'aria-label': name });
    bindSwitch(sw, on => {
      const next = model.views.map(v => v.id).filter(id => (id === view.id ? on : settings.views.includes(id)));
      if (next.length === 0) return; // at least one view stays on
      set('views', next);
      sync();
    });
    viewSwitches.set(view.id, sw);
    views.append(el('div', { class: 'row' }, [
      el('span', { class: 'row-text' }, [
        el('span', { class: 'row-title', text: name }),
        el('span', { class: 'row-desc', text: t(`view.${view.id}.desc`) })
      ]),
      sw
    ]));
  }

  markLock = radioGroup($('lock'), ['dim', 'off', 'keep'].map(value => ({ value, label: t(`system.lock.${value}`) })),
    value => { set('lockScreen', value); markLock(value); }, (button, option) => { button.textContent = option.label; });

  markGame = radioGroup($('game'), ['off', 'system', 'clock'].map(value => ({ value, label: t(`views.game.${value}`) })),
    value => { set('gameView', value); sync(); }, (button, option) => { button.textContent = option.label; });

  markSeconds = radioGroup($('seconds'), model.secondsChoices.map(s => ({ value: s, label: t('views.secondsValue', { n: s }) })),
    value => { set('viewSeconds', value); markSeconds(value); },
    (button, option) => { button.textContent = option.label; });

  // Themes: a chip painted with the theme's own background and accent
  markTheme = radioGroup($('themes'), model.themes.map(t => ({ ...t, value: t.id })),
    value => { set('theme', value); markTheme(value); },
    (button, theme) => {
      button.className = 'swatch';
      button.setAttribute('aria-label', theme.name);
      const stops = theme.stops.join(', ');
      button.append(
        el('span', {
          class: 'swatch-chip',
          style: { background: `linear-gradient(${theme.angle}deg, ${stops})`, '--chip-accent': theme.accent }
        }),
        el('span', { class: 'swatch-name', text: theme.name })
      );
      button.querySelector('.swatch-chip').style.setProperty('--chip-accent', theme.accent);
    });

  // Clock fonts: each button shows the digits in its own font
  markFont = radioGroup($('fonts'), model.fonts.map(f => ({ ...f, value: f.id })),
    value => { set('font', value); markFont(value); },
    (button, font) => {
      button.textContent = '12:30';
      button.title = font.name;
      button.setAttribute('aria-label', font.name);
      button.style.fontFamily = `"${font.family}", sans-serif`;
      button.style.fontStyle = font.italic ? 'italic' : 'normal';
      button.style.fontWeight = String(font.weight);
    });

  // Brightness: live label, changes sent at most every 120 ms while dragging
  const range = $('brightness');
  let pending = null;
  range.addEventListener('input', () => {
    showBrightness(+range.value);
    if (pending) return;
    pending = setTimeout(() => { pending = null; set('brightness', +range.value); }, 120);
  });
  range.addEventListener('change', () => set('brightness', +range.value));

  bindSwitch($('use24h'), on => { set('use24h', on); sync(); });

  // Dim at night: the times are sent once a full time is typed; the brightness like the main one
  bindSwitch($('night'), on => { set('nightDim', on); sync(); });
  for (const [id, key] of [['night-start', 'nightStart'], ['night-end', 'nightEnd']]) {
    $(id).addEventListener('change', event => { if (event.target.value) set(key, event.target.value); });
  }
  const night = $('night-brightness');
  let nightPending = null;
  night.addEventListener('input', () => {
    showNightBrightness(+night.value);
    if (nightPending) return;
    nightPending = setTimeout(() => { nightPending = null; set('nightBrightness', +night.value); }, 120);
  });
  night.addEventListener('change', () => set('nightBrightness', +night.value));
  $('diagnostics').addEventListener('click', () => send({ type: 'diagnostics' }));
  bindSwitch($('updates'), on => { set('checkUpdates', on); sync(); });
  bindSwitch($('approx'), on => { set('approxCpuTemp', on); sync(); });
  $('orientation').addEventListener('change', event => { set('orientation', event.target.value); });
  bindSwitch($('screen'), on => { setSwitch($('screen'), on); send({ type: 'screen', on }); });
  $('resume').addEventListener('click', () => send({ type: 'hold', view: null }));
  bindSwitch($('autostart'), on => { setSwitch($('autostart'), on); send({ type: 'autostart', value: on }); });
  bindSwitch($('admin'), on => { setSwitch($('admin'), on); send({ type: 'admin', value: on }); });

  // World clocks: three selects, "None" first
  const world = $('world');
  world.replaceChildren();
  worldSelects.length = 0;
  for (let slot = 0; slot < model.worldMax; slot++) {
    const select = el('select', { class: 'select', 'aria-label': t('world.slot', { n: slot + 1 }) }, [
      el('option', { value: '', text: t('world.none') }),
      ...model.worldCities.map(c => el('option', { value: c.timeZoneId, text: c.label }))
    ]);
    select.addEventListener('change', () => {
      set('worldClocks', worldSelects.map(s => s.value).filter(Boolean));
      sync();
    });
    worldSelects.push(select);
    world.append(select);
  }

  buildSummary();
  buildCapture();
  buildBusy();
  buildHistory();
  buildGuide();
  buildTabs();
  buildDesigns();
  buildAlerts();
  buildCitySearch();
}

/* ------------------------------ tabs ------------------------------ */

/** Shows the cards of one tab (data-tab) and marks its button. */
function showTab(id) {
  for (const tab of document.querySelectorAll('#tabs [role="tab"]')) {
    const on = tab.dataset.tab === id;
    tab.setAttribute('aria-selected', String(on));
    tab.tabIndex = on ? 0 : -1;
  }
  for (const card of document.querySelectorAll('.panel > .card[data-tab]')) card.classList.toggle('off-tab', card.dataset.tab !== id);
  document.querySelector('.panel').scrollTop = 0;
  if (id === 'health') {
    send({ type: 'history' });
    send({ type: 'drives' });
  }
}

/** Tabs with one tab stop and arrow keys between them (WAI-ARIA tabs pattern). */
function buildTabs() {
  const tabs = [...document.querySelectorAll('#tabs [role="tab"]')];
  tabs.forEach((tab, index) => {
    tab.addEventListener('click', () => showTab(tab.dataset.tab));
    tab.addEventListener('keydown', event => {
      const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
      if (!step) return;
      event.preventDefault();
      const next = tabs[(index + step + tabs.length) % tabs.length];
      next.focus();
      showTab(next.dataset.tab);
    });
  });
  showTab('screen');
}

/* ------------------------------ first-run guide ------------------------------ */

let guideStep = 0;
let statusState = 'starting';
let markGuideTheme = () => {};

function buildGuide() {
  const views = $('guide-views');
  views.replaceChildren();
  for (const view of model.views) {
    const chip = el('button', { class: 'guide-view', type: 'button', 'aria-pressed': 'false', 'data-view': view.id }, [
      el('strong', { text: t(`view.${view.id}.name`) }),
      el('span', { text: t(`view.${view.id}.desc`) })
    ]);
    chip.addEventListener('click', () => {
      const on = chip.getAttribute('aria-pressed') !== 'true';
      const next = model.views.map(v => v.id).filter(id => (id === view.id ? on : settings.views.includes(id)));
      if (next.length === 0) return; // at least one view stays on
      set('views', next);
      sync();
    });
    views.append(chip);
  }
  markGuideTheme = radioGroup($('guide-themes'), model.themes.map(theme => ({ ...theme, value: theme.id })),
    value => { set('theme', value); markGuideTheme(value); markTheme(value); },
    (button, theme) => {
      button.className = 'swatch';
      button.setAttribute('aria-label', theme.name);
      button.append(
        el('span', { class: 'swatch-chip', style: { background: `linear-gradient(${theme.angle}deg, ${theme.stops.join(', ')})`, '--chip-accent': theme.accent } }),
        el('span', { class: 'swatch-name', text: theme.name })
      );
    });

  $('guide-next').addEventListener('click', () => (guideStep === 2 ? closeGuide() : showGuideStep(guideStep + 1)));
  $('guide-back').addEventListener('click', () => showGuideStep(guideStep - 1));
  $('guide-skip').addEventListener('click', closeGuide);
  // Escape closes it like Skip does, and counts as seen.
  $('guide').addEventListener('cancel', event => { event.preventDefault(); closeGuide(); });
  $('status-help').addEventListener('click', () => showGuide(0));
  if (!settings.guideDone) showGuide(0);
}

function showGuide(step) {
  showGuideStep(step);
  if (!$('guide').open) $('guide').showModal();
}

function closeGuide() {
  $('guide').close();
  if (!settings.guideDone) set('guideDone', true);
}

function showGuideStep(step) {
  guideStep = step;
  for (const page of document.querySelectorAll('.guide-page')) page.hidden = Number(page.dataset.step) !== step;
  $('guide-step').textContent = t('guide.step', { n: step + 1, of: 3 });
  $('guide-back').hidden = step === 0;
  $('guide-next').textContent = t(step === 2 ? 'guide.done' : 'guide.next');
  syncGuide();
}

/** Follows the settings and the screen's status while the guide is open. */
function syncGuide() {
  for (const chip of document.querySelectorAll('.guide-view')) chip.setAttribute('aria-pressed', String(settings.views.includes(chip.dataset.view)));
  markGuideTheme(settings.theme);
  $('guide-status').textContent = $('status-text').textContent;
  $('guide-status').dataset.state = statusState;
  $('guide-help-notFound').hidden = statusState !== 'notFound';
  $('guide-help-busy').hidden = statusState !== 'busy';
}

/* ------------------------------ temperature history ------------------------------ */

// The two series, in a fixed order and colour (validated for colour blindness against the card's surface).
const HISTORY_SERIES = [
  { id: 'cpu', label: 'CPU', color: '#338ced' },
  { id: 'gpu', label: 'GPU', color: '#e76624' }
];
let history = null;
let clearArmed = 0;

/** The Drives card: one row per drive, its state as a word, its life as a bar, and why when it is not good. */
function showDrives(message) {
  const list = $('drives-list'), status = $('drives-status');
  const number = new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 0 });
  const amount = gb => (gb >= 1000
    ? new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 1 }).format(gb / 1000) + ' TB'
    : number.format(gb) + ' GB');
  list.replaceChildren();
  const drives = message.drives || [];
  // Nothing is read on its own here: the button reads, and says so while it does.
  $('drives-read').disabled = !!message.reading;
  const when = message.read && new Date(message.read).toLocaleString(document.documentElement.lang,
    message.today ? { hour: '2-digit', minute: '2-digit' } : { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  if (message.reading) status.textContent = t('drives.reading');
  else if (!message.read) status.textContent = t('drives.notRead');
  else if (!drives.length) status.textContent = t('drives.none');
  else if (drives.every(d => d.source === 'windows')) status.textContent = t('drives.windowsOnly');
  else status.textContent = t('drives.read', { time: when });
  status.dataset.state = drives.some(d => d.state === 'caution' || d.state === 'bad') ? 'warn' : '';

  for (const d of drives) {
    const item = document.createElement('li');
    item.className = 'drive';
    item.dataset.state = d.state;
    const name = document.createElement('span');
    name.className = 'drive-name';
    name.textContent = d.name;
    if (['nvme', 'ssd', 'hdd'].includes(d.kind)) {
      const kind = document.createElement('small');
      kind.textContent = t({ nvme: 'drives.kind.nvme', ssd: 'drives.kind.ssd', hdd: 'drives.kind.hdd' }[d.kind]);
      name.append(kind);
    }
    const state = document.createElement('span');
    state.className = 'drive-state';
    state.textContent = t({ good: 'drives.state.good', caution: 'drives.state.caution', bad: 'drives.state.bad' }[d.state] ?? 'drives.state.unknown');
    item.append(name, state);

    const facts = [];
    if (d.life != null) facts.push(t(d.lifeEstimated ? 'drives.lifeEstimated' : 'drives.life', { life: number.format(d.life) }));
    if (d.writtenGb != null) facts.push(t('drives.written', { amount: amount(d.writtenGb) }));
    if (d.hours != null) facts.push(t('drives.hours', { hours: number.format(d.hours) }));
    if (d.asleep) facts.push(t('drives.asleep'));
    if (facts.length) {
      const line = document.createElement('span');
      line.className = 'drive-facts';
      line.textContent = facts.join(' · ');
      item.append(line);
    }
    // What made it caution or bad: the counts that tell a failing drive. The cable's errors come after, as a note.
    const found = d.findings || {};
    const why = [
      ['belowThreshold', 'drives.belowThreshold'], ['reallocated', 'drives.reallocated'], ['pending', 'drives.pending'],
      ['uncorrectable', 'drives.uncorrectable'], ['reportedUncorrectable', 'drives.reportedUncorrectable'],
      ['spinRetry', 'drives.spinRetry'], ['mediaErrors', 'drives.mediaErrors']
    ].filter(([id]) => found[id] > 0).map(([id, key]) => t(key, { count: number.format(found[id]) }));
    if (why.length) {
      const line = document.createElement('span');
      line.className = 'drive-why';
      line.textContent = why.join(' · ');
      item.append(line);
    }
    if (found.crc > 0) {
      const line = document.createElement('span');
      line.className = 'drive-facts';
      // On a drive that is failing anyway, the errors may well be the drive's own: the cable is not blamed then.
      line.textContent = t(d.state === 'good' ? 'drives.crc' : 'drives.crcFailing', { count: number.format(found.crc) });
      item.append(line);
    }
    if (d.life != null) {
      const bar = document.createElement('span');
      bar.className = 'drive-life';
      bar.setAttribute('aria-hidden', 'true');
      const fill = document.createElement('i');
      fill.style.width = Math.max(0, Math.min(100, d.life)) + '%';
      bar.append(fill);
      item.append(bar);
    }
    list.append(item);
  }
}

function buildHistory() {
  bindSwitch($('hotter'), on => set('hotterWarning', on));
  bindSwitch($('drive-warn'), on => set('driveWarning', on));
  $('history-cleaned').addEventListener('click', () => {
    send({ type: 'historyCleaned' });
    $('history-cleaned').dataset.state = 'done';
  });
  // Deleting cannot be undone: the first press asks, a second one within a few seconds deletes.
  $('history-clear').addEventListener('click', () => {
    const button = $('history-clear');
    if (Date.now() < clearArmed) {
      clearArmed = 0;
      button.textContent = t('history.clearButton');
      delete button.dataset.state;
      send({ type: 'historyClear' });
      return;
    }
    clearArmed = Date.now() + 4000;
    button.textContent = t('history.clearConfirm');
    button.dataset.state = 'failed';
    setTimeout(() => {
      if (clearArmed && Date.now() >= clearArmed) {
        clearArmed = 0;
        button.textContent = t('history.clearButton');
        delete button.dataset.state;
      }
    }, 4100);
  });
}

function monthName(month, style) {
  const [year, m] = month.split('-').map(Number);
  return new Date(year, m - 1, 1).toLocaleDateString(document.documentElement.lang, style);
}

function degrees(value) {
  return new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 0 }).format(value) + ' °C';
}

function signedDegrees(value) {
  return new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 1, signDisplay: 'exceptZero' }).format(value) + ' °C';
}

function showHistory(message) {
  history = message;
  const months = message.months;
  const known = months.some(m => m.cpu != null || m.gpu != null);
  const kb = Math.max(message.size / 1024, message.size ? 0.1 : 0);
  $('history-size').textContent = t('history.size', {
    size: new Intl.NumberFormat(document.documentElement.lang, { style: 'unit', unit: 'kilobyte', maximumFractionDigits: kb < 10 ? 1 : 0 }).format(kb)
  });
  $('history-clear').disabled = message.days === 0;

  // What it says now: nothing yet, still learning, or how it compares with the weeks before.
  const parts = HISTORY_SERIES.map(s => ({ ...s, now: message[s.id] })).filter(s => s.now);
  const status = $('history-status');
  delete status.dataset.state;
  if (message.days === 0) {
    status.textContent = t('history.empty');
  } else if (parts.length === 0) {
    status.textContent = message.days === 1 ? t('history.learningOne') : t('history.learning', { days: message.days });
  } else {
    const hottest = parts.reduce((a, b) => (b.now.degrees > a.now.degrees ? b : a));
    if (hottest.now.degrees >= 8) {
      // Without a power reading the part is compared at the same load, and the text says so.
      status.textContent = t(hottest.now.perWattNow == null ? 'history.hotterLoad' : 'history.hotter', { part: hottest.label, degrees: degrees(hottest.now.degrees), detail: perWattNote(hottest.now) });
      status.dataset.state = 'warn';
    } else {
      status.textContent = t('history.normal', { compare: parts.map(p => `${p.label} ${signedDegrees(p.now.degrees)}${fanNote(p.now)}`).join(', ') });
    }
  }

  $('history-chart').hidden = !known;
  $('history-table-wrap').hidden = !known;
  if (known) drawHistory();
}

/** A month's value: by power, the rise over idle ("+18 °C"); by load, the temperature itself. */
function value(part, v) {
  return history[part + 'Method']?.method === 'power' ? signedDegrees(v) : degrees(v);
}

/** " (0.30 → 0.45 °C/W)": how much it rises per watt, before and now. */
function perWattNote(now) {
  if (now.perWattBefore == null || now.perWattNow == null) return '';
  const f = new Intl.NumberFormat(document.documentElement.lang, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  return t('history.perWatt', { before: f.format(now.perWattBefore), now: f.format(now.perWattNow) }) + fanNote(now);
}

/** " · fan +12%" when the fan turns clearly faster or slower than before at the same power. */
function fanNote(now) {
  if (now.fanPercent == null || Math.abs(now.fanPercent) < 5) return '';
  return ' · ' + t('history.fan', { percent: new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 0, signDisplay: 'exceptZero' }).format(now.fanPercent) });
}

/** A line per part over the last twelve months, a dashed mark where the PC was cleaned, a tip on hover. */
function drawHistory() {
  const months = history.months;
  const W = 460, H = 170, left = 34, right = 34, top = 10, bottom = 24;
  const values = months.flatMap(m => [m.cpu, m.gpu]).filter(v => v != null);
  let low = Math.floor((Math.min(...values) - 3) / 5) * 5, high = Math.ceil((Math.max(...values) + 3) / 5) * 5;
  if (high - low < 20) high = low + 20;
  if ((high - low) % 10) high += 5; // the middle line on a whole degree
  const x = i => left + (i * (W - left - right)) / (months.length - 1);
  const y = v => top + ((high - v) * (H - top - bottom)) / (high - low);
  const svg = [];
  svg.push(`<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="${t('history.title')}">`);
  // Recessive grid: three lines, their degrees on the left.
  for (let i = 0; i <= 2; i++) {
    const v = low + ((high - low) * i) / 2;
    svg.push(`<line class="grid" x1="${left}" x2="${W - right}" y1="${y(v)}" y2="${y(v)}"/>`);
    svg.push(`<text class="axis" x="${left - 6}" y="${y(v) + 4}" text-anchor="end">${Math.round(v)}°</text>`);
  }
  months.forEach((m, i) => {
    svg.push(`<text class="axis" x="${x(i)}" y="${H - 6}" text-anchor="middle">${monthName(m.month, { month: 'narrow' })}</text>`);
  });
  // The cleanings, by month.
  const cleanedMonths = new Set(history.cleaned.map(day => day.slice(0, 7)));
  months.forEach((m, i) => {
    if (cleanedMonths.has(m.month)) svg.push(`<line class="cleaned" x1="${x(i)}" x2="${x(i)}" y1="${top}" y2="${H - bottom}"/>`);
  });
  for (const series of HISTORY_SERIES) {
    // A gap where a month is unknown, never a line drawn across it.
    let path = '', pen = false, last = null;
    months.forEach((m, i) => {
      const v = m[series.id];
      if (v == null) { pen = false; return; }
      path += `${pen ? 'L' : 'M'}${x(i).toFixed(1)},${y(v).toFixed(1)}`;
      pen = true;
      last = i;
    });
    if (last == null) continue;
    svg.push(`<path d="${path}" fill="none" stroke="${series.color}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>`);
    months.forEach((m, i) => {
      if (m[series.id] != null) svg.push(`<circle cx="${x(i)}" cy="${y(m[series.id])}" r="4" fill="${series.color}" stroke="var(--surface)" stroke-width="2"/>`);
    });
    // Named at its end, so the colour is never the only thing that tells the two apart.
    svg.push(`<text class="label" x="${x(last) + 8}" y="${y(months[last][series.id]) + 4}">${series.label}</text>`);
  }
  svg.push(`<line class="cross" id="history-cross" x1="0" x2="0" y1="${top}" y2="${H - bottom}" visibility="hidden"/>`);
  // One hit area per month, as wide as its column.
  months.forEach((m, i) => {
    const w = (W - left - right) / (months.length - 1);
    svg.push(`<rect class="hit" data-index="${i}" x="${x(i) - w / 2}" y="0" width="${w}" height="${H}"/>`);
  });
  svg.push('</svg>');
  $('history-plot').innerHTML = svg.join('');

  // How each part is followed: by power, the rise over its idle at its usual watts; without a power reading, by load.
  const usual = method => (!method ? '' : t(method.method === 'power' ? 'history.bandPower' : 'history.band', { from: method.from, to: method.to }));
  $('history-legend').innerHTML = HISTORY_SERIES.map(s =>
    `<span><i style="background:${s.color}"></i>${s.label} <small>${usual(history[s.id + 'Method'])}</small></span>`).join('') +
    (cleanedMonths.size ? `<span><i class="dash"></i>${t('history.cleanedMark')}</span>` : '');

  const tip = $('history-tip'), cross = $('history-cross'), plot = $('history-plot');
  for (const hit of plot.querySelectorAll('.hit')) {
    hit.addEventListener('mouseenter', () => {
      const i = Number(hit.dataset.index), m = months[i];
      cross.setAttribute('x1', x(i));
      cross.setAttribute('x2', x(i));
      cross.setAttribute('visibility', 'visible');
      const rows = HISTORY_SERIES.map(s =>
        `<span><i style="background:${s.color}"></i>${s.label}<b>${m[s.id] == null ? '–' : value(s.id, m[s.id])}</b></span>`).join('');
      tip.innerHTML = `<strong>${monthName(m.month, { month: 'long', year: 'numeric' })}</strong>${rows}` +
        (cleanedMonths.has(m.month) ? `<em>${t('history.cleanedMark')}</em>` : '');
      tip.hidden = false;
      const box = plot.getBoundingClientRect();
      const px = (x(i) / W) * box.width;
      tip.style.left = `${Math.min(Math.max(px - tip.offsetWidth / 2, 0), box.width - tip.offsetWidth)}px`;
    });
  }
  plot.onmouseleave = () => { tip.hidden = true; cross.setAttribute('visibility', 'hidden'); };

  // The same numbers as a table, for whoever reads better that way (or with a screen reader).
  $('history-table').innerHTML = `<thead><tr><th>${t('history.month')}</th>${HISTORY_SERIES.map(s => `<th>${s.label}</th>`).join('')}</tr></thead><tbody>` +
    months.filter(m => m.cpu != null || m.gpu != null).map(m =>
      `<tr><td>${monthName(m.month, { month: 'long', year: 'numeric' })}</td>${HISTORY_SERIES.map(s => `<td>${m[s.id] == null ? '–' : value(s.id, m[s.id])}</td>`).join('')}</tr>`).join('') +
    '</tbody>';
}

/* ------------------------------ microphone and camera ------------------------------ */

/** Sends the warning's settings with one part changed. */
function setCapture(patch) {
  set('capture', { ...settings.capture, ...patch });
  syncCapture();
}

function buildCapture() {
  bindSwitch($('capture-mic'), mic => setCapture({ mic }));
  bindSwitch($('capture-camera'), camera => setCapture({ camera }));
  const corner = $('capture-corner');
  corner.replaceChildren(...model.captureCorners.map(id => el('option', { value: id, text: t(`capture.corner.${id}`) })));
  corner.addEventListener('change', () => setCapture({ corner: corner.value }));
}

function syncCapture() {
  const capture = settings.capture;
  setSwitch($('capture-mic'), capture.mic);
  setSwitch($('capture-camera'), capture.camera);
  $('capture-corner').value = capture.corner;
  // Neither watched: no warning, so no corner for it.
  // Where the camera cannot be seen, its switch is left out and a note says why.
  const camera = model.cameraSeen !== false;
  $('capture-camera-row').hidden = !camera;
  $('capture-camera-note').hidden = camera;
  $('capture-corner-field').hidden = !capture.mic && !(camera && capture.camera);
}

/* ------------------------------ summary after a game ------------------------------ */

/** Sends the summary's settings with one part changed. */
function setSummary(patch) {
  set('gameSummary', { ...settings.gameSummary, ...patch });
  syncSummary();
}

function buildSummary() {
  bindSwitch($('summary'), on => setSummary({ on }));
  $('summary-replay').addEventListener('click', () => send({ type: 'replaySummary' }));
  $('drives-read').addEventListener('click', () => send({ type: 'readDrives' }));
  markSummarySeconds = radioGroup($('summary-seconds'),
    model.summarySeconds.map(s => ({ value: s, label: t('views.secondsValue', { n: s }) })),
    value => setSummary({ seconds: value }), (button, option) => { button.textContent = option.label; });
  markSummaryMinutes = radioGroup($('summary-minutes'),
    model.summaryMinutes.map(m => ({ value: m, label: t('games.minutesValue', { n: m }) })),
    value => setSummary({ minMinutes: value }), (button, option) => { button.textContent = option.label; });

  // One select per place, "None" first: the summary shows the chosen ones in order, empty places left out.
  const list = $('summary-items');
  list.replaceChildren();
  summarySelects.length = 0;
  for (let slot = 0; slot < model.summaryMax; slot++) {
    const select = el('select', { class: 'select', 'aria-label': t('games.slot', { n: slot + 1 }) }, [
      el('option', { value: '', text: t('world.none') }),
      ...model.summaryItems.map(id => el('option', { value: id, text: t(`games.item.${id}`) }))
    ]);
    select.addEventListener('change', () => setSummary({ items: summarySelects.map(s => s.value).filter(Boolean) }));
    summarySelects.push(select);
    list.append(select);
  }
}

function syncSummary() {
  const summary = settings.gameSummary;
  setSwitch($('summary'), summary.on);
  $('summary-options').hidden = !summary.on;
  markSummarySeconds(summary.seconds);
  markSummaryMinutes(summary.minMinutes);
  summarySelects.forEach((select, slot) => {
    select.value = summary.items[slot] || '';
    select.classList.toggle('empty', !select.value);
    // A reading already chosen in another place is not offered twice.
    for (const option of select.options) {
      option.disabled = option.value !== '' && option.value !== select.value && summary.items.includes(option.value);
    }
  });
}

/* ------------------------------ apps seen as games ------------------------------ */

let gameApps = { apps: [], now: null }; // from the app: the apps seen as games, the latest first, and the one playing now

/**
 * A row per app seen as a game, with a switch: off marks it as no game (settings.notGames), so it no longer changes
 * the screen nor gets a summary. An app marked as no game keeps its row even once it is no longer among those seen,
 * by its program's name, so it can be switched on again.
 */
function syncGameApps() {
  if (!model || !settings) return;
  const notGames = settings.notGames || [];
  const seen = gameApps.apps || [];
  const rows = [...seen, ...notGames.filter(id => !seen.some(app => app.id === id)).map(id => ({ id, name: id, seen: null }))];
  const list = $('game-apps');
  // Rebuilt on every change: the switch that had the focus gets it back.
  const focused = list.contains(document.activeElement) ? document.activeElement.dataset.app : null;
  list.replaceChildren(...rows.map(app => {
    const counts = !notGames.includes(app.id);
    const now = counts && app.id === gameApps.now;
    const sw = el('button', { class: 'switch', role: 'switch', 'data-app': app.id, 'aria-label': t('games.appCounts', { app: app.name }) });
    setSwitch(sw, counts);
    bindSwitch(sw, on => {
      set('notGames', on ? notGames.filter(id => id !== app.id) : [...notGames, app.id]);
      syncGameApps();
    });
    const state = !counts ? t('games.appNotGame')
      : now ? t('games.appNow')
      : app.seen ? t('games.appSeen', { date: app.seen }) : '';
    const item = el('li', { class: 'game-app' }, [
      el('span', { class: 'game-app-text' }, [
        // The program's file under its name, when that says something else: two apps may share a name.
        el('span', { class: 'game-app-name' }, app.name.toLowerCase() === app.id ? [app.name] : [app.name, el('small', { text: `${app.id}.exe` })]),
        el('span', { class: 'game-app-state', text: state })
      ]),
      sw
    ]);
    if (now) item.dataset.now = '';
    if (!counts) item.dataset.off = '';
    return item;
  }));
  $('game-apps-empty').hidden = rows.length > 0;
  if (focused) list.querySelector(`[data-app="${CSS.escape(focused)}"]`)?.focus();
}

/* ------------------------------ what keeps the PC busy ------------------------------ */

// From the app: the apps seen keeping the PC busy (busy now, then the history's), the ones busy now, and the history.
let busyInfo = { apps: [], now: [], episodes: [] };
let busyShowAll = false;
let busyClearArmed = 0;
const BUSY_SHOWN = 8; // episodes listed before "Show all"

/** Sends the busy settings with one part changed. */
function setBusy(patch) {
  set('busy', { ...settings.busy, ...patch });
  syncBusy();
}

function buildBusy() {
  bindSwitch($('busy-on'), on => setBusy({ on }));
  $('busy-more').addEventListener('click', () => {
    busyShowAll = !busyShowAll;
    syncBusy();
  });
  // Deleting cannot be undone: the first press asks, a second one within a few seconds deletes.
  $('busy-clear').addEventListener('click', () => {
    const button = $('busy-clear');
    if (Date.now() < busyClearArmed) {
      busyClearArmed = 0;
      button.textContent = t('history.clearButton');
      delete button.dataset.state;
      send({ type: 'busyClear' });
      return;
    }
    busyClearArmed = Date.now() + 4000;
    button.textContent = t('history.clearConfirm');
    button.dataset.state = 'failed';
    setTimeout(() => {
      if (busyClearArmed && Date.now() >= busyClearArmed) {
        busyClearArmed = 0;
        button.textContent = t('history.clearButton');
        delete button.dataset.state;
      }
    }, 4100);
  });
}

/**
 * The Screen tab: the switch, and a row per app seen keeping the PC busy with a switch of its own; off leaves it out
 * (settings.busy.ignore), so it no longer counts. An app left out keeps its row once gone from the history. svchost's
 * row stands for every Windows service. The Health tab: the history, the latest first.
 */
function syncBusy() {
  if (!model || !settings) return;
  const busy = settings.busy;
  setSwitch($('busy-on'), busy.on);
  $('busy-options').hidden = !busy.on;

  const seen = busyInfo.apps || [];
  const rows = [...seen, ...busy.ignore.filter(id => !seen.some(app => app.id === id)).map(id => ({ id, name: id, seen: null, gone: true }))];
  const list = $('busy-apps');
  const focused = list.contains(document.activeElement) ? document.activeElement.dataset.app : null;
  list.replaceChildren(...rows.map(app => {
    const name = app.id === 'svchost' ? t('busy.services') : app.name || app.id;
    const counts = !busy.ignore.includes(app.id);
    const now = counts && (busyInfo.now || []).includes(app.id);
    const sw = el('button', { class: 'switch', role: 'switch', 'data-app': app.id, 'aria-label': t('busy.appCounts', { app: name }) });
    setSwitch(sw, counts);
    bindSwitch(sw, on => setBusy({ ignore: on ? busy.ignore.filter(id => id !== app.id) : [...busy.ignore, app.id] }));
    const state = !counts ? t('busy.appLeftOut')
      : now ? t('busy.appNow')
      : app.seen ? t('busy.appSeen', { date: app.seen }) : '';
    const item = el('li', { class: 'game-app' }, [
      el('span', { class: 'game-app-text' }, [
        el('span', { class: 'game-app-name' }, name.toLowerCase() === app.id ? [name] : [name, el('small', { text: `${app.id}.exe` })]),
        el('span', { class: 'game-app-state', text: state })
      ]),
      sw
    ]);
    if (now) item.dataset.busy = '';
    if (!counts) item.dataset.off = '';
    return item;
  }));
  $('busy-apps-empty').hidden = rows.length > 0;
  if (focused) list.querySelector(`[data-app="${CSS.escape(focused)}"]`)?.focus();

  const episodes = busyInfo.episodes || [];
  $('busy-history-status').textContent = episodes.length === 0 ? t('busy.historyEmpty') : '';
  $('busy-history-status').hidden = episodes.length > 0;
  const percent = new Intl.NumberFormat(document.documentElement.lang, { style: 'percent' });
  const shown = busyShowAll ? episodes : episodes.slice(0, BUSY_SHOWN);
  $('busy-history').replaceChildren(...shown.map(e => {
    const when = [e.start, e.length];
    if (e.during) when.push(e.during.game ? t('busy.duringGame', { game: e.during.name }) : t('busy.duringVideo'));
    return el('li', { class: 'busy-entry' }, [
      el('span', { class: 'busy-when', text: when.join(' · ') }),
      el('span', { class: 'busy-what' }, e.apps.map(a => el('span', {}, [a.name, el('b', { text: percent.format(a.share / 100) })])))
    ]);
  }));
  const more = $('busy-more');
  more.hidden = episodes.length <= BUSY_SHOWN;
  more.textContent = busyShowAll ? t('busy.less') : t('busy.more', { count: episodes.length });
  $('busy-clear').disabled = episodes.length === 0;
}

/* ------------------------------ sync from settings ------------------------------ */

function sync() {
  if (!model || !settings) return;
  for (const [id, sw] of viewSwitches) {
    const on = settings.views.includes(id);
    setSwitch(sw, on);
    // the last view on cannot be switched off: it stays fully visible, and says why
    const last = on && settings.views.length === 1;
    sw.title = last ? t('views.lastOn') : '';
    sw.setAttribute('aria-disabled', String(last));
  }
  // A view's own cards only while it can show: the system view also comes up in games when chosen there
  // (the same rule as Sensors.SetEnabled in DisplayService).
  const system = settings.views.includes('system') || settings.gameView === 'system';
  $('design-card').hidden = !system;
  $('alerts-card').hidden = !system;
  $('weather-card').hidden = !settings.views.includes('weather');
  $('world-card').hidden = !settings.views.includes('world');
  markSeconds(settings.viewSeconds);
  markTheme(settings.theme);
  markFont(settings.font);
  // never move a control the user is dragging: the app's answer can be a step behind the pointer
  if (document.activeElement !== $('brightness')) $('brightness').value = settings.brightness;
  showBrightness(+$('brightness').value);
  setSwitch($('use24h'), settings.use24h);
  setSwitch($('updates'), settings.checkUpdates);
  setSwitch($('approx'), settings.approxCpuTemp);
  setSwitch($('hotter'), settings.hotterWarning);
  setSwitch($('drive-warn'), settings.driveWarning);
  $('orientation').value = settings.orientation;
  document.body.classList.toggle('portrait', settings.orientation.startsWith('portrait'));
  for (const img of [$('preview'), $('summary-thumb'), ...document.querySelectorAll('.design-thumb')]) {
    img.width = settings.orientation.startsWith('portrait') ? 320 : 480;
    img.height = settings.orientation.startsWith('portrait') ? 480 : 320;
  }
  setSwitch($('night'), settings.nightDim);
  $('night-options').hidden = !settings.nightDim;
  for (const [id, key] of [['night-start', 'nightStart'], ['night-end', 'nightEnd']]) {
    if (document.activeElement !== $(id)) $(id).value = settings[key];
  }
  if (document.activeElement !== $('night-brightness')) $('night-brightness').value = settings.nightBrightness;
  showNightBrightness(+$('night-brightness').value);
  markLock(settings.lockScreen);
  markGame(settings.gameView);
  syncSummary();
  syncGameApps();
  syncBusy();
  syncCapture();
  if ($('guide').open) syncGuide();
  syncDesign();
  syncAlerts();

  worldSelects.forEach((select, slot) => {
    select.value = settings.worldClocks[slot] || '';
    select.classList.toggle('empty', !select.value);
  });

  const current = $('city-current');
  current.replaceChildren();
  if (settings.weatherCity) {
    const city = settings.weatherCity;
    const place = el('span', {}, [el('strong', { text: city.name }), city.region ? `, ${city.region}` : '']);
    current.append(...tNodes('weather.showing', { city: place }));
  } else {
    current.textContent = t('weather.none');
  }
}

function showBrightness(value) {
  $('brightness-value').textContent = `${value}%`;
  $('brightness').style.setProperty('--fill', `${value}%`);
  dimPreview();
}

let nightNow = false; // the last frame said the night dimming is on

/**
 * The preview as bright as the screen: the slider while it moves, or the night brightness when that is lower and
 * on now. Never fully dark, so the picture stays readable at 0%: the panel's backlight is not linear either.
 */
function dimPreview() {
  if (!settings) return;
  const day = +$('brightness').value;
  const value = nightNow && settings.nightBrightness < day ? settings.nightBrightness : day;
  document.querySelector('.preview').style.setProperty('--dim', (0.15 + 0.85 * value / 100).toFixed(3));
}

function showNightBrightness(value) {
  $('night-brightness-value').textContent = `${value}%`;
  $('night-brightness').style.setProperty('--fill', `${value}%`);
  dimPreview();
}

function syncSystem(system) {
  if (!system) return;
  setSwitch($('autostart'), system.autostart);
  setSwitch($('admin'), system.admin);
  // Installed for one user only, Vigil does not start with administrator rights without asking: any program could
  // change its files (Installation.ForAllUsers in Settings.cs).
  $('admin-desc').textContent = t(system.admin && system.elevated
    ? (system.allUsers ? 'system.admin.on' : 'system.admin.onEachStart')
    : system.admin
      ? 'system.admin.denied'
      : system.allUsers ? 'system.admin.off' : 'system.admin.offEachStart');
}

/* ------------------------------ system design ------------------------------ */

let markDesign;
const colorInputs = { accent: 'color-accent', secondary: 'color-secondary', alert: 'color-alert' };

function buildDesigns() {
  markDesign = radioGroup($('designs'), model.designs.map(d => ({ ...d, value: d.id })),
    value => { set('systemDesign', value); syncDesign(); },
    (button, design) => {
      button.className = 'design';
      const name = t(`design.${design.id}.name`);
      button.setAttribute('aria-label', name + '. ' + t(`design.${design.id}.desc`));
      button.append(
        el('img', { class: 'design-thumb', alt: '', width: '480', height: '320', 'data-design': design.id }),
        el('span', { class: 'design-name', text: name }));
    });

  for (const [key, id] of Object.entries(colorInputs)) {
    $(id).addEventListener('input', () => queueStyle({ [key]: $(id).value.toUpperCase() }));
  }
  $('reset-colors').addEventListener('click', resetStyle);

  // Custom design: one select per card
  const tiles = $('tiles');
  tiles.replaceChildren();
  tileSelects.length = 0;
  for (let slot = 0; slot < 6; slot++) {
    const select = el('select', { class: 'select', 'aria-label': t('design.tile', { n: slot + 1 }) },
      model.metrics.map(m => el('option', { value: m.id, text: t(`metric.${m.id}`) })));
    select.addEventListener('change', () => {
      settings.customTiles = tileSelects.map(s => s.value);
      set('customTiles', settings.customTiles);
    });
    tileSelects.push(select);
    tiles.append(select);
  }
}

const tileSelects = [];

const styleOf = design => (settings.designs && settings.designs[design]) || {};

/** The colours the user changed for the design on show, sent once they stop (a colour picker fires on every drag). */
let styleTimer = null;
function queueStyle(patch) {
  const design = settings.systemDesign;
  const merged = { ...styleOf(design), ...patch };
  settings.designs = { ...settings.designs, [design]: merged };
  $('reset-colors').disabled = false;
  clearTimeout(styleTimer);
  styleTimer = setTimeout(() => send({ type: 'set', key: 'designStyle', value: { design, ...merged } }), 150);
}

function resetStyle() {
  clearTimeout(styleTimer);
  const design = settings.systemDesign;
  const designs = { ...settings.designs };
  delete designs[design];
  settings.designs = designs;
  send({ type: 'set', key: 'designStyle', value: { design, accent: null, secondary: null, alert: null } });
  syncDesign();
}

/* ------------------------------ alerts ------------------------------ */

const alertRanges = [['alert-cpu', 'cpuTemp'], ['alert-gpu', 'gpuTemp'], ['alert-drive', 'driveTemp']];

/** The limits, sent once the slider stops (one message per drag, not per degree). */
let alertTimer = null;
function queueAlerts(patch) {
  settings.alerts = { ...settings.alerts, ...patch };
  clearTimeout(alertTimer);
  alertTimer = setTimeout(() => send({ type: 'set', key: 'alerts', value: settings.alerts }), 150);
}

function buildAlerts() {
  for (const [id, key] of alertRanges) {
    const range = $(id);
    range.min = model.alertRange.min;
    range.max = model.alertRange.max;
    range.addEventListener('input', () => { showAlertLimit(id); queueAlerts({ [key]: +range.value }); });
  }
  bindSwitch($('alert-fill'), on => { setSwitch($('alert-fill'), on); queueAlerts({ fill: on }); });
  bindSwitch($('alert-outline'), on => { setSwitch($('alert-outline'), on); queueAlerts({ outline: on }); });
}

function showAlertLimit(id) {
  const range = $(id);
  $(`${id}-value`).textContent = range.value + ' °C';
  range.style.setProperty('--fill', ((range.value - range.min) / (range.max - range.min)) * 100 + '%');
}

function syncAlerts() {
  const alerts = settings.alerts || model.alertDefaults;
  for (const [id, key] of alertRanges) {
    if (document.activeElement !== $(id)) $(id).value = alerts[key];
    showAlertLimit(id);
  }
  setSwitch($('alert-fill'), alerts.fill);
  setSwitch($('alert-outline'), alerts.outline);
}

function syncDesign() {
  if (!model || !settings) return;
  markDesign(settings.systemDesign);
  const info = model.designs.find(d => d.id === settings.systemDesign);
  $('design-desc').textContent = info ? t(`design.${info.id}.desc`) : '';
  $('tiles-field').hidden = settings.systemDesign !== 'custom';
  tileSelects.forEach((select, slot) => {
    if (document.activeElement !== select) select.value = settings.customTiles[slot];
  });

  const own = styleOf(settings.systemDesign);
  const defaults = settings.styleDefaults;
  for (const [key, id] of Object.entries(colorInputs)) {
    const input = $(id);
    if (document.activeElement !== input) input.value = (own[key] || defaults[key]).toLowerCase();
  }
  $('reset-colors').disabled = !Object.values(own).some(v => v != null);
}

/* ------------------------------ status and preview ------------------------------ */

function showStatus(state, text, key = state) {
  $('status').dataset.state = state;
  $('status-text').textContent = text;
  statusState = key;
  // Help with the screen, while it cannot be reached.
  $('status-help').hidden = key !== 'notFound' && key !== 'busy';
  if ($('guide').open) syncGuide();
}

/* ------------------------------ quick controls ------------------------------ */

const viewName = id => t(`view.${id}.short`);

let nowFor = '';
let markNow = null;

/** Under the preview: the views that take turns (a click keeps one on), the brightness note and the screen switch. */
function showControls(frame) {
  if (!model || !settings) return;

  // One button per view switched on, rebuilt only when that list changes.
  const key = settings.views.join();
  if (key !== nowFor) {
    nowFor = key;
    markNow = radioGroup($('now'), settings.views.map(id => ({ value: id })),
      id => send({ type: 'hold', view: id }),
      (button, option) => { button.textContent = viewName(option.value); });
  }
  markNow(frame.view);
  const ready = new Set(frame.ready);
  [...$('now').children].forEach((button, index) => {
    const waiting = !ready.has(settings.views[index]);
    button.disabled = waiting;
    button.title = waiting ? t('controls.waiting') : '';
  });

  const now = $('now');
  now.dataset.held = String(!!frame.held);
  $('resume').hidden = !frame.held;
  $('rotation').textContent =
    !frame.screenOn ? t('controls.off')
    : frame.gaming ? t('controls.gaming', { view: viewName(frame.view) })
    : frame.summary ? t('controls.summary')
    : frame.held ? t('controls.held', { view: viewName(frame.held) })
    : frame.next ? t('controls.next', { view: viewName(frame.next), seconds: frame.nextIn })
    : settings.views.length > 1 ? t('controls.othersWaiting')
    : t('controls.single');

  setSwitch($('screen'), frame.screenOn);
  document.querySelector('.preview').dataset.off = String(!frame.screenOn);

  // At night the backlight may be lower than the slider says: tell, so the slider does not look broken.
  const dimmed = frame.night && settings.nightBrightness < settings.brightness;
  nightNow = !!frame.night;
  dimPreview();
  $('brightness-note').hidden = !dimmed;
  if (dimmed) $('brightness-note').textContent = t('controls.nightDimmed', { value: settings.nightBrightness, time: settings.nightEnd });
}

/* ------------------------------ city search ------------------------------ */

let searchId = 0;
let results = [];
let active = -1;

function buildCitySearch() {
  const input = $('city');
  let timer = null;

  input.addEventListener('input', () => {
    clearTimeout(timer);
    const name = input.value.trim();
    if (name.length < 2) { closeResults(); return; }
    timer = setTimeout(() => send({ type: 'searchCity', id: ++searchId, name }), 350);
  });

  input.addEventListener('keydown', event => {
    const list = $('city-results');
    if (event.key === 'Escape') { closeResults(); return; }
    if (list.hidden || results.length === 0) return;
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      active = (active + (event.key === 'ArrowDown' ? 1 : -1) + results.length) % results.length;
      markActive();
    } else if (event.key === 'Enter' && active >= 0) {
      event.preventDefault();
      pick(results[active]);
    }
  });

  input.addEventListener('blur', () => setTimeout(closeResults, 150));
}

function showCityResults(message) {
  if (message.id !== searchId) return; // an older search answered late
  const list = $('city-results');
  results = message.cities || [];
  active = results.length ? 0 : -1;
  list.replaceChildren();
  if (message.error) {
    list.append(el('li', { class: 'result-empty', text: t('weather.searchFailed') }));
  } else if (results.length === 0) {
    list.append(el('li', { class: 'result-empty', text: t('weather.noMatch') }));
  }
  results.forEach((city, index) => {
    list.append(el('li', {
      id: `city-${index}`,
      role: 'option',
      'aria-selected': 'false',
      onmousedown: event => { event.preventDefault(); pick(city); },
      onmousemove: () => { active = index; markActive(); }
    }, [
      el('span', { class: 'result-name', text: city.name }),
      el('span', { class: 'result-region', text: city.region || '' })
    ]));
  });
  list.hidden = false;
  $('city').setAttribute('aria-expanded', 'true');
  markActive();
}

function markActive() {
  [...$('city-results').querySelectorAll('[role="option"]')].forEach((item, index) => {
    item.setAttribute('aria-selected', String(index === active));
  });
  $('city').setAttribute('aria-activedescendant', active >= 0 ? `city-${active}` : '');
}

function pick(city) {
  set('weatherCity', city);
  $('city').value = '';
  closeResults();
  sync();
}

function closeResults() {
  $('city-results').hidden = true;
  $('city').setAttribute('aria-expanded', 'false');
  results = [];
  active = -1;
}
