'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const video = $('video');
  const STORAGE = 'sneakyfit.scanner.';
  const state = { connected: false, deviceId: '', mode: 'ready', barcode: '', product: null, destination: null, pending: null,
    stream: null, controls: null, generation: 0, starting: false, timer: null, candidate: '', candidateTime: 0, candidateHits: 0,
    ignored: '', ignoreUntil: 0, torch: false, meals: [], sending: false, lastLookup: 0 };
  const storage = {
    get(key) { try { return JSON.parse(localStorage.getItem(STORAGE + key)); } catch { return null; } },
    set(key, value) { try { localStorage.setItem(STORAGE + key, JSON.stringify(value)); } catch { /* Storage can be disabled by the browser. */ } },
    remove(key) { try { localStorage.removeItem(STORAGE + key); } catch { } }
  };
  const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
  const show = (element, visible) => { (typeof element === 'string' ? $(element) : element).hidden = !visible; };
  const text = (id, value) => { $(id).textContent = value || ''; };
  const dialogOpen = () => Boolean(document.querySelector('dialog[open]'));
  class ApiError extends Error { constructor(message, status = 0) { super(message); this.status = status; } }
  async function api(path, method = 'GET', body) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 20000);
    try {
      const response = await fetch('/sneakyfit/api/' + path, { method, credentials: 'same-origin', cache: 'no-store', signal: controller.signal,
        headers: { 'X-SneakyFit-Client': 'scanner', ...(body ? { 'Content-Type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined });
      const result = await response.json().catch(() => null);
      if (!result) throw new ApiError('Сервер не подтвердил запрос. Повторите ещё раз.');
      if (!response.ok) throw new ApiError(result.error || (response.status === 401 ? 'Подключите телефон заново.' : 'Не получилось. Попробуйте ещё раз.'), response.status);
      return result;
    } catch (error) {
      if (error instanceof ApiError) throw error;
      throw new ApiError(navigator.onLine === false ? 'Нет интернета. Повторите после подключения.' : 'Сервер не ответил. Попробуйте ещё раз.');
    } finally { clearTimeout(timer); }
  }
  function status(mode, title, detail = '') {
    state.mode = mode;
    $('viewfinder').dataset.state = ({ unknown: 'missing', incomplete: 'missing', 'lookup-error': 'error', 'send-error': 'error', 'camera-error': 'error', lookup: 'sending' })[mode] || mode;
    text('scan-status', title); text('scan-detail', detail);
    show('add-missing', mode === 'unknown' || mode === 'incomplete');
    text('add-missing', mode === 'incomplete' ? 'Уточнить КБЖУ' : 'Внести продукт');
    show('retry-operation', mode === 'lookup-error' || mode === 'send-error');
    show('clear-result', mode === 'unknown' || mode === 'incomplete' || mode === 'lookup-error');
    show('scan-actions', ['unknown', 'incomplete', 'lookup-error', 'send-error'].includes(mode));
    for (const id of ['date', 'meal', 'grams', 'manual']) $(id).disabled = ['lookup', 'sending', 'send-error'].includes(mode);
  }
  function savePreferences() { storage.set('preferences', { date: $('date').value, meal: $('meal').value, grams: $('grams').value, savedOn: today() }); }
  function setMeals(meals) {
    const defaults = [{ name: 'Завтрак', time: '08:30' }, { name: 'Обед', time: '13:00' }, { name: 'Перекус', time: '16:00' }, { name: 'Ужин', time: '19:00' }];
    state.meals = Array.isArray(meals) && meals.length ? meals.filter(m => typeof m.name === 'string' && /^\d{2}:\d{2}$/.test(m.time)) : defaults;
    if (!state.meals.length) state.meals = defaults;
    $('meal').replaceChildren(...state.meals.map(m => { const option = document.createElement('option'); option.value = m.name; option.textContent = m.name; return option; }));
    const previous = storage.get('preferences');
    const now = new Date(); const time = String(now.getHours()).padStart(2, '0') + ':' + String(now.getMinutes()).padStart(2, '0');
    const chronological = [...state.meals].sort((a, b) => a.time.localeCompare(b.time));
    const defaultMeal = chronological.filter(m => m.time <= time).at(-1) || chronological[0];
    $('meal').value = previous?.savedOn === today() && state.meals.some(m => m.name === previous.meal) ? previous.meal : defaultMeal.name;
    $('date').value = previous?.savedOn === today() && /^\d{4}-\d{2}-\d{2}$/.test(previous.date) ? previous.date : today();
    $('grams').value = Number(previous?.grams) > 0 && Number(previous.grams) <= 10000 ? previous.grams : 100;
  }
  function destination() {
    const grams = Number($('grams').value); const date = $('date').value; const meal = state.meals.find(m => m.name === $('meal').value);
    if (!date || !meal || !Number.isFinite(grams) || grams < 1 || grams > 10000) { $('grams').reportValidity(); $('date').reportValidity(); return null; }
    savePreferences();
    return { date, meal: meal.name, mealTime: meal.time, grams, kind: date > today() ? 'planned' : 'eaten' };
  }
  function normalizeBarcode(value) {
    const code = String(value).trim();
    if (!/^(?:\d{8}|\d{12}|\d{13}|\d{14})$/.test(code)) return null;
    let sum = 0;
    for (let i = code.length - 2, n = 0; i >= 0; i--, n++) sum += Number(code[i]) * (n % 2 === 0 ? 3 : 1);
    if ((10 - sum % 10) % 10 !== Number(code.at(-1))) return null;
    return code.length === 12 ? '0' + code : code;
  }
  function observe(raw) {
    if (!state.connected || dialogOpen() || !['ready', 'unknown', 'incomplete', 'lookup-error', 'camera-error'].includes(state.mode)) return;
    const barcode = normalizeBarcode(raw); if (!barcode) return;
    const now = Date.now();
    if (barcode === state.ignored && now < state.ignoreUntil) return;
    if (barcode === state.barcode && state.mode !== 'ready') return;
    if (barcode !== state.candidate || now - state.candidateTime > 1400) { state.candidate = barcode; state.candidateHits = 1; }
    else state.candidateHits++;
    state.candidateTime = now;
    if (state.candidateHits >= 2 && now - state.lastLookup >= 700) { state.candidateHits = 0; void lookup(barcode); }
  }
  async function lookup(barcode, retry = false) {
    if (state.pending || !state.connected) return;
    const selected = retry ? state.destination : destination(); if (!selected) return;
    state.barcode = barcode; state.destination = selected; state.product = null; state.lastLookup = Date.now();
    status('lookup', 'Ищу продукт…', barcode);
    try {
      const product = await api('barcode/' + encodeURIComponent(barcode));
      if (!state.connected) return;
      state.product = product;
      if (!['100g', '100ml'].includes(product.basis) || ['calories', 'protein', 'fat', 'carbs'].some(key => product[key] === null || product[key] === undefined || !Number.isFinite(product[key]))) {
        status('incomplete', 'В базе не хватает КБЖУ', product.name || barcode); return;
      }
      await queue();
    } catch (error) {
      if (error.status === 401) { unauthorized(); return; }
      if (error.status === 404) { status('unknown', 'Нет в базе', barcode); navigator.vibrate?.(35); }
      else status('lookup-error', 'Не удалось проверить', error.message);
    }
  }
  async function queue(custom) {
    if (!state.pending) {
      if (!state.destination) return;
      state.pending = { deviceId: state.deviceId, request: { barcode: state.barcode, operationId: crypto.randomUUID(), ...state.destination, ...(custom ? { custom } : {}) } };
      storage.set('pending', state.pending);
    }
    await sendPending();
  }
  async function sendPending() {
    if (state.sending || !state.pending || state.pending.deviceId !== state.deviceId) return;
    state.sending = true;
    const pending = state.pending;
    status('sending', 'Отправляю…', state.product?.name || pending.request.barcode);
    try {
      const result = await api('inbox', 'POST', pending.request);
      if (!state.connected || pending !== state.pending) return;
      if (result.queued !== true || !result.id) throw new ApiError('Сервер не подтвердил сохранение. Повторите ещё раз.');
      state.pending = null; storage.remove('pending');
      stopCamera(); state.mode = 'success'; show('scanner', false); show('success', true);
      text('success-name', result.product?.name || state.product?.name || pending.request.custom?.name || pending.request.barcode);
      const date = new Date(pending.request.date + 'T12:00:00');
      const day = pending.request.date === today() ? 'Сегодня' : date.toLocaleDateString('ru', { day: 'numeric', month: 'short' });
      const unit = (result.product?.basis || state.product?.basis || pending.request.custom?.basis) === '100ml' ? 'мл' : 'г';
      text('success-destination', `${day} · ${pending.request.meal.toLocaleLowerCase('ru')} · ${pending.request.grams} ${unit}`);
      navigator.vibrate?.([30, 40, 30]);
    } catch (error) {
      if (error.status === 401) unauthorized();
      else if (error.status === 400 || error.status === 404) {
        state.pending = null; storage.remove('pending'); status('incomplete', 'Уточните продукт', error.message);
      } else if (error.status === 409) {
        state.pending = null; storage.remove('pending'); status('lookup-error', 'Конфликт сохранения', 'Проверьте дневник перед повтором.');
      } else status('send-error', 'Не отправлено', error.message);
    } finally { state.sending = false; }
  }
  let decoderLoading;
  function loadDecoder() {
    if (window.ZXingBrowser) return Promise.resolve();
    if (!decoderLoading) decoderLoading = new Promise((resolve, reject) => {
      const script = document.createElement('script'); script.src = '/sneakyfit/vendor/zxing-browser-0.1.5.min.js';
      script.onload = resolve; script.onerror = () => { decoderLoading = null; script.remove(); reject(new Error('decoder')); }; document.head.append(script);
    });
    return decoderLoading;
  }
  async function fallbackDecoder(stream, generation) {
    await loadDecoder(); if (generation !== state.generation) return;
    const reader = new ZXingBrowser.BrowserMultiFormatReader(undefined, { delayBetweenScanAttempts: 180, delayBetweenScanSuccess: 250 });
    const controls = await reader.decodeFromStream(stream, video, result => { if (generation === state.generation && result) observe(result.getText()); });
    if (generation !== state.generation) controls.stop(); else state.controls = controls;
  }
  async function startCamera() {
    if (!state.connected || state.stream || state.starting || document.hidden || state.mode === 'success') return;
    state.starting = true; const generation = ++state.generation; show('camera-start', false);
    try {
      if (!navigator.mediaDevices?.getUserMedia) throw new Error('unsupported');
      const stream = await navigator.mediaDevices.getUserMedia({ audio: false, video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1080 } } });
      if (generation !== state.generation || document.hidden) { stream.getTracks().forEach(track => track.stop()); return; }
      state.stream = stream; video.srcObject = stream; await video.play();
      const track = stream.getVideoTracks()[0]; const capabilities = track.getCapabilities?.() || {};
      if (capabilities.focusMode?.includes('continuous')) await track.applyConstraints({ advanced: [{ focusMode: 'continuous' }] }).catch(() => {});
      show('torch', Boolean(capabilities.torch));
      let native = null;
      try {
        if ('BarcodeDetector' in window) {
          const formats = await BarcodeDetector.getSupportedFormats();
          const wanted = ['ean_13', 'ean_8', 'upc_a'];
          if (wanted.every(format => formats.includes(format))) native = new BarcodeDetector({ formats: wanted });
        }
      } catch { }
      if (generation !== state.generation) return;
      if (native) {
        let failures = 0;
        const tick = async () => {
          if (generation !== state.generation) return;
          try { if (video.readyState >= 2) { const found = await native.detect(video); if (generation !== state.generation) return; for (const item of found) observe(item.rawValue); failures = 0; } }
          catch { if (++failures >= 3 && generation === state.generation) { try { await fallbackDecoder(stream, generation); } catch { if (generation === state.generation) cameraFailure(new Error('decoder')); } return; } }
          if (generation === state.generation) state.timer = setTimeout(tick, 180);
        };
        void tick();
      } else await fallbackDecoder(stream, generation);
      if (state.mode === 'camera-error') status('ready', 'Наведите на штрихкод');
    } catch (error) { if (generation === state.generation) cameraFailure(error); }
    finally {
      state.starting = false;
      if (generation !== state.generation && state.connected && !document.hidden && state.mode !== 'success' && $('camera-start').hidden) void startCamera();
    }
  }
  function stopCamera() {
    ++state.generation; clearTimeout(state.timer); state.controls?.stop(); state.controls = null;
    state.stream?.getTracks().forEach(track => track.stop()); state.stream = null; video.srcObject = null;
    state.torch = false; $('torch').setAttribute('aria-pressed', 'false'); show('torch', false);
  }
  function cameraFailure(error) {
    stopCamera();
    if (!state.pending && !['unknown', 'incomplete', 'lookup-error'].includes(state.mode)) status('camera-error', error.name === 'NotAllowedError' ? 'Разрешите доступ к камере' : 'Камера недоступна', 'Можно ввести штрихкод вручную');
    show('camera-start', true);
  }
  function reset() {
    if (state.pending) return;
    state.ignored = state.barcode; state.ignoreUntil = Date.now() + 2200;
    state.barcode = ''; state.product = null; state.destination = null; state.candidate = ''; state.candidateHits = 0;
    show('success', false); show('scanner', true); status('ready', 'Наведите на штрихкод'); void startCamera();
  }
  function openDialog(id) { $(id).showModal(); document.body.classList.add('modal-open'); }
  for (const dialog of document.querySelectorAll('dialog')) {
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    dialog.addEventListener('close', () => { if (!dialogOpen()) document.body.classList.remove('modal-open'); });
  }
  $('manual').addEventListener('click', () => { $('manual-code').value = ''; text('manual-error', ''); openDialog('manual-dialog'); });
  $('manual-form').addEventListener('submit', event => {
    event.preventDefault(); const barcode = normalizeBarcode($('manual-code').value);
    if (!barcode) { text('manual-error', 'Проверьте цифры штрихкода.'); return; }
    $('manual-dialog').close(); void lookup(barcode);
  });
  $('add-missing').addEventListener('click', () => {
    const form = $('product-form'); form.reset(); text('product-barcode', state.barcode); text('product-error', '');
    form.querySelector('h2').textContent = state.product ? 'Уточнить продукт' : 'Новый продукт';
    for (const key of ['name', 'brand', 'calories', 'protein', 'fat', 'carbs']) form.elements[key].value = state.product?.[key] ?? '';
    form.elements.basis.value = ['100g', '100ml'].includes(state.product?.basis) ? state.product.basis : '100g';
    openDialog('product-dialog');
  });
  $('product-form').addEventListener('submit', async event => {
    event.preventDefault(); const form = event.currentTarget; const data = new FormData(form);
    const custom = { name: String(data.get('name')).trim(), brand: String(data.get('brand')).trim() || null, basis: data.get('basis') };
    for (const key of ['calories', 'protein', 'fat', 'carbs']) custom[key] = Number(data.get(key));
    if (!custom.name || custom.protein + custom.fat + custom.carbs > 105) { text('product-error', custom.name ? 'Проверьте сумму БЖУ.' : 'Введите название.'); return; }
    $('product-dialog').close(); await queue(custom);
  });
  $('retry-operation').addEventListener('click', () => { if (state.pending) void sendPending(); else void lookup(state.barcode, true); });
  $('clear-result').addEventListener('click', reset); $('next').addEventListener('click', reset);
  $('camera-start').addEventListener('click', () => void startCamera());
  for (const id of ['date', 'meal', 'grams']) $(id).addEventListener('change', () => {
    savePreferences();
    if (['unknown', 'incomplete', 'lookup-error'].includes(state.mode)) state.destination = destination();
  });
  $('torch').addEventListener('click', async () => {
    const track = state.stream?.getVideoTracks()[0]; if (!track) return;
    try { await track.applyConstraints({ advanced: [{ torch: !state.torch }] }); state.torch = !state.torch; $('torch').setAttribute('aria-pressed', String(state.torch)); $('torch').setAttribute('aria-label', state.torch ? 'Выключить фонарик' : 'Включить фонарик'); } catch { show('torch', false); }
  });
  function unauthorized() {
    state.connected = false; updateInstallOffer(); stopCamera(); show('scanner', false); show('success', false); show('account', false); show('welcome', true); show('paste-pair', true); show('retry-session', false);
    text('welcome-status', 'Откройте QR-код в SneakyFit на ПК.');
  }
  function deviceName() { return /iPhone|iPad/.test(navigator.userAgent) ? 'iPhone / iPad' : /Android/.test(navigator.userAgent) ? 'Android' : 'Браузер'; }
  function pairingSecret() {
    const code = new URLSearchParams(location.hash.slice(1)).get('pair');
    if (code) { try { sessionStorage.setItem(STORAGE + 'pair', code); } catch { } history.replaceState(null, '', location.pathname + location.search); return code; }
    try { return sessionStorage.getItem(STORAGE + 'pair'); } catch { return null; }
  }
  async function connect(invite) {
    show('retry-session', false); show('paste-pair', false); text('welcome-status', 'Подключаю…');
    try {
      const session = invite ? await api('session', 'POST', { invite, deviceName: deviceName() }) : await api('session');
      if (!session.connected || !session.deviceId) throw new ApiError('Откройте QR-код в SneakyFit на ПК.', 401);
      if (invite) { try { sessionStorage.removeItem(STORAGE + 'pair'); } catch { } }
      state.connected = true; state.deviceId = session.deviceId; setMeals(session.meals);
      text('device-name', session.deviceName || deviceName()); text('connection-label', 'Подключено');
      show('welcome', false); show('account', true); show('scanner', true);
      updateInstallOffer();
      const pending = storage.get('pending');
      if (pending?.deviceId === state.deviceId && pending.request?.operationId && pending.request?.barcode) { state.pending = pending; state.barcode = pending.request.barcode; const { date, meal, mealTime, grams, kind } = pending.request; state.destination = { date, meal, mealTime, grams, kind }; await sendPending(); }
      else { state.pending = null; if (pending) storage.remove('pending'); status('ready', 'Наведите на штрихкод'); }
      void startCamera();
    } catch (error) {
      text('welcome-status', error.status === 401 && !invite ? 'Откройте QR-код в SneakyFit на ПК.' : error.message);
      show('paste-pair', true); show('retry-session', ![400, 401, 403, 404, 410].includes(error.status));
      if (invite && [400, 401, 403, 404, 410].includes(error.status)) { try { sessionStorage.removeItem(STORAGE + 'pair'); } catch { } }
    }
  }
  $('retry-session').addEventListener('click', () => void connect(pairingSecret()));
  $('paste-pair').addEventListener('click', () => { text('pair-error', ''); openDialog('pair-dialog'); });
  $('pair-form').addEventListener('submit', async event => {
    event.preventDefault(); let invite = $('pair-code').value.trim();
    try { if (/^https?:\/\//i.test(invite)) invite = new URLSearchParams(new URL(invite).hash.slice(1)).get('pair') || ''; } catch { invite = ''; }
    if (!/^[A-Za-z0-9_-]{20,100}$/.test(invite)) { text('pair-error', 'Вставьте код или ссылку с ПК.'); return; }
    $('pair-dialog').close(); $('pair-code').value = '';
    try { sessionStorage.setItem(STORAGE + 'pair', invite); } catch { }
    await connect(invite);
  });
  $('disconnect').addEventListener('click', async () => {
    $('disconnect').disabled = true;
    try { await api('session', 'DELETE'); state.pending = null; storage.remove('pending'); $('account').open = false; unauthorized(); }
    catch (error) { text('device-name', error.message); }
    finally { $('disconnect').disabled = false; }
  });
  document.addEventListener('visibilitychange', () => { if (document.hidden) stopCamera(); else { void startCamera(); if (state.pending && state.connected) void sendPending(); } });
  window.addEventListener('pagehide', stopCamera);
  window.addEventListener('pageshow', event => { if (event.persisted) void startCamera(); });
  window.addEventListener('online', () => { text('connection-label', 'Подключено'); if (state.pending && state.connected) void sendPending(); });
  window.addEventListener('offline', () => { text('connection-label', 'Нет сети'); });
  let installPrompt;
  const installedView = matchMedia('(display-mode: standalone)');
  const appleMobile = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  function updateInstallOffer() {
    const installed = installedView.matches || navigator.standalone || storage.get('installed');
    const available = state.connected && !installed;
    show('install', available);
    show('install-banner', available && !storage.get('install-dismissed'));
  }
  function dismissInstallOffer() {
    storage.set('install-dismissed', true);
    show('install-banner', false);
  }
  function installInstructions() {
    text('install-help', appleMobile
      ? 'Нажмите «Поделиться», затем «На экран Домой» и «Добавить».'
      : 'Откройте меню браузера и выберите «Установить приложение» или «Добавить на главный экран».');
    openDialog('install-dialog');
  }
  async function addShortcut() {
    $('account').open = false;
    if (!installPrompt) { installInstructions(); return; }
    const prompt = installPrompt;
    installPrompt = null;
    try {
      await prompt.prompt();
      await prompt.userChoice;
      dismissInstallOffer();
    } catch { installInstructions(); }
  }
  $('install').addEventListener('click', addShortcut);
  $('install-action').addEventListener('click', addShortcut);
  $('install-later').addEventListener('click', dismissInstallOffer);
  window.addEventListener('beforeinstallprompt', event => {
    event.preventDefault(); installPrompt = event;
    storage.remove('installed'); updateInstallOffer();
  });
  window.addEventListener('appinstalled', () => {
    installPrompt = null; storage.set('installed', true); updateInstallOffer();
  });
  installedView.addEventListener?.('change', updateInstallOffer);
  if ('serviceWorker' in navigator) window.addEventListener('load', () => { navigator.serviceWorker.register('/sneakyfit/sw.js', { scope: '/sneakyfit/' }).catch(() => {}); });
  void connect(pairingSecret());
})();
