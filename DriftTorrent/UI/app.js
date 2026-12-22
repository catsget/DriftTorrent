'use strict';

const $ = selector => document.querySelector(selector);
const html = (el, content) => {
  if (el._html !== content) { el.innerHTML = content; el._html = content; }
};
const esc = data => String(data ?? '').replace(/[&<>"']/g, c =>
  ({'&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;'})[c]);
const icon = name => `<svg class="ico" aria-hidden="true"><use href="icons.svg#${name}"/></svg>`;
const btn = (cmd, label, glyph = '', cls = '', attrs = '') =>
  `<button data-cmd="${cmd}" class="${cls}" ${attrs}>${glyph ? icon(glyph) : ''}${label}</button>`;
const tool = (command, title, glyph, cls = '') => btn(command, '', glyph, 'icon ' + cls, `title="${title}" aria-label="${title}"`);
const plural = (n, one, few, many) => n % 100 >= 11 && n % 100 <= 14 ? many :
  n % 10 === 1 ? one : n % 10 >= 2 && n % 10 <= 4 ? few : many;
const format = (n, max = 1) => n.toLocaleString('ru-RU', { maximumFractionDigits: max });
const size = (n, speed = false, rich = false) => {
  let unit = 0;
  while (n >= 1024 && unit < 5) { n /= 1024; ++unit; }
  const suffix = ['Б','КБ','МБ','ГБ','ТБ','ПБ'][unit] + (speed ? '/с' : '');
  return format(n) + ' ' + (rich ? `<small>${suffix}</small>` : suffix);
};
const eta = seconds => seconds < 60 ? 'меньше минуты' : seconds < 3600 ?
  Math.ceil(seconds / 60) + ' мин' : seconds < 86400 ? Math.ceil(seconds / 3600) + ' ч' :
  Math.ceil(seconds / 86400) + ' дн.';
const bar = n => `<span class="progress"><i style="width:${Math.min(100, Math.max(n,0))}%"></i></span>`;
document.querySelectorAll('i[data-icon]').forEach(el => el.outerHTML = icon(el.dataset.icon));

const modal = $('dialog'), menu = $('#menu'), search = $('#search');
const filters = [
  ['all', 'Все торренты', 'layers'],
  ['downloading', 'Загружаются', 'arrow-down-to-line'],
  ['seeding', 'Раздаются', 'arrow-up-from-line'],
  ['paused', 'На паузе', 'circle-pause'],
  ['done', 'Завершены', 'circle-check'],
  ['error', 'Ошибки', 'circle-alert']
];
const statuses = {
  downloading: ['Загрузка', 'mint'], seeding: ['Раздача', 'accent'],
  paused: ['На паузе', 'muted'], checking: ['Проверка', 'blue'],
  metadata: ['Получение метаданных', 'blue'], starting: ['Запуск', 'blue'], error: ['Ошибка', 'red']
};
const colors = ['#a590ff', '#51cfb5', '#f2ac63', '#699ffb', '#ef78a2', '#d4c765'];
let state, active = 'all', category = '', selected = '', sort = 'date', seq = 0, toastTimer;
const calls = new Map();
function rpc(command, args = {}) {
  return new Promise((resolve,reject) => {
    calls.set(++seq, {resolve, reject});
    window.chrome.webview.postMessage({command, seq, ...args});
  });
}
function toast(text) {
  clearTimeout(toastTimer);
  $('#toast').textContent = text;
  $('#toast').hidden = false;
  toastTimer = setTimeout(() => $('#toast').hidden = true, 3250);
}
function report(error) {
  const message = error?.message || String(error);
  if (modal.open) $('#problem').textContent = message;
  else toast(message);
}
window.addEventListener('unhandledrejection', e => report(e.reason));
window.addEventListener('error', e => report(e.message));
window.chrome.webview.addEventListener('message', ({data}) => {
  if (data.kind === 'reply') {
    const task = calls.get(data.seq);
    calls.delete(data.seq);
    if (task) data.error ? task.reject(new Error(data.error)) : task.resolve(data.result);
  }
  if (data.kind === 'state') {
    state = data;
    render();
    sample();
    if (data.hasIncoming) openNext();
  }
  if (data.kind === 'state' || data.kind === 'window') {
    const max = $('[data-cmd=max]');
    max.title = data.maximized ? 'Восстановить' : 'Развернуть';
    html(max, icon(data.maximized ? 'copy' : 'square'));
  }
  if (data.kind === 'error') report(data.error);
});

function matches(r, key) {
  if (key === 'all') return true;
  if (key === 'done') return r.done;
  if (key === 'downloading') return ['downloading','starting','checking','metadata'].includes(r.status);
  if (key === 'category') return r.category === category;
  return r.status === key;
}

const sorters = {
  date: ['Сначала новые', (a,b) => b.added.localeCompare(a.added)],
  name: ['По названию', (a,b) => a.name.localeCompare(b.name, 'ru', {numeric:true})],
  size: ['По размеру', (a,b) => b.size - a.size],
  progress: ['По прогрессу', (a,b) => b.progress - a.progress],
  speed: ['По скорости', (a,b) => b.down - a.down]
};
function render() {
  if (!state) return;
  const { rows, settings, categories, disk } = state;
  document.documentElement.classList.toggle('light',settings.light);
  $('#queue').classList.toggle('compact',settings.compact);
  const layout = $('[data-cmd=layout]');
  layout.title = settings.compact ? 'Обычный список' : 'Компактный список';
  html(layout, icon(settings.compact ? 'rows-3' : 'list'));
  html($('#filters'), filters.map(([key, name, glyph]) =>
    btn('filter', `${name}<span>${rows.filter(r=>matches(r,key)).length}</span>`, glyph,
      key === active ? 'active' : '', `data-key="${key}"`)).join(''));
  html($('#categories'), categories.map((name, n) =>
    btn('category', `<i class="dot" style="--color:${colors[n%colors.length]}"></i><b class="truncate">${esc(name)}</b>
      <span>${rows.filter(r=>r.category===name).length || ''}</span>`, '', category === name ? 'active' : '',
    `data-index="${n}" title="${esc(name)} · Правая кнопка для изменения"`)).join(''));
  html($('#disk'), disk ? `<div>${icon('hard-drive')}Диск ${esc(disk.name)}</div>
    ${bar((1-disk.free/disk.total)*100)}<p>Свободно ${size(disk.free)}<span class="capacity"> из ${size(disk.total)}</span></p>` : '');
  if (pending && modal.open) renderSpace();
  const peers = rows.reduce((n,r)=>n+r.peers,0);
  html($('#peers'), `${peers} <small>${plural(peers,'пир','пира','пиров')}</small>`);
  for (const dir of ['down','up']) html($('#'+dir),size(state[dir],true,true));
  renderQueue();
}
function renderQueue() {
  if (!state) return;
  const q = search.value.toLowerCase().trim();
  const list = state.rows.filter(r=>matches(r,active) && r.name.toLowerCase().includes(q)).sort(sorters[sort][1]);
  const title = q ? 'Результаты поиска' : category || filters.find(f=>f[0]===active)[1];
  html($('h1'), `<span class="truncate">${esc(title)}</span><small>${list.length}</small>`);
  if (!list.some(r => r.id === selected)) selected = '';
  const queue = $('#queue');
  if (!list.length) {
    if (q || active !== 'all') {
      html(queue, `<div class="empty">${icon(q ? 'search' : 'layers')}
        <h2>${q ? 'Ничего не найдено' : 'Список пуст'}</h2>
        <p>${q ? 'Попробуйте другое название или измените фильтр.' : 'Здесь пока нет торрентов.'}</p>
        ${btn('reset','Все торренты','arrow-left','secondary')}</div>`);
    } else {
      html(queue, `<div class="empty"><img src="empty.svg" alt="" draggable="false">
        <h2>Здесь появятся ваши торренты</h2>
        <p>Перетащите .torrent-файл в окно или добавьте magnet-ссылку</p>
        <div>${btn('pick','Открыть файл','folder-open','secondary')}
        ${btn('magnet','Magnet-ссылка','magnet','secondary')}</div></div>`);
    }
    return;
  }

  // Keep each row mounted so a speed update cannot steal a click or reset scrolling.
  if (queue._html !== undefined) { queue.replaceChildren(); delete queue._html; }
  const ids = new Set(list.map(r=>r.id));
  for (const el of [...queue.children]) if (!ids.has(el.dataset.id)) el.remove();
  list.forEach((r, index) => {
    let el = document.getElementById('t-'+r.id);
    if (!el) {
      el = document.createElement('div');
      el.id = 't-'+r.id;
      el.dataset.id = r.id;
      el.tabIndex = 0;
      el.innerHTML = `<div class="file-icon"></div><div class="summary"></div><div class="actions"></div>`;
    }
    if (el !== queue.children[index]) queue.insertBefore(el, queue.children[index] || null);
    const [label, color] = statuses[r.status];
    const paused = ['paused','error'].includes(r.status);
    const ext = r.name.split('.').at(-1).toLowerCase();
    const glyph = r.count > 1 ? 'folder' : /^(mp4|mkv|avi|mov)$/.test(ext) ? 'film' :
      /^(mp3|flac|wav)$/.test(ext) ? 'music-2' : /^(zip|rar|7z|gz)$/.test(ext) ? 'file-archive' :
      /^(iso|msi|exe)$/.test(ext) ? 'package' : 'file';
    el.className = 'row' + (selected === r.id ? ' selected' : '');
    el.style.setProperty('--color','var(--'+color+')');
    html(el.firstElementChild,icon(glyph));
    html(el.children[1],`<div class="line"><b class="truncate" title="${esc(r.name)}">${esc(r.name)}</b>
      <span class="status">${label} · ${format(r.progress)}%</span></div>
      ${bar(r.progress)}
      <div class="meta"><span>${r.size ? size(r.size) : 'Размер неизвестен'}</span>
      <span class="mint">${icon('arrow-down')}${size(r.down,true)}</span>
      <span class="accent">${icon('arrow-up')}${size(r.up,true)}</span>
      <span>${r.peers} ${plural(r.peers,'пир','пира','пиров')}</span>
      ${r.category ? `<span class="truncate">${esc(r.category)}</span>` : ''}
      ${r.down && r.size && !r.done ? `<span class="eta">≈ ${eta(r.size*(1-r.progress/100)/r.down)}</span>` : ''}
      </div>`);
    html(el.lastElementChild, (paused ? tool('resume','Запустить','play') : tool('pause','Приостановить','pause'))
      + tool('open','Показать в папке','folder-open') + tool('itemMenu','Другие действия','more-horizontal'));
  });
}
const historyData = {down: Array(40).fill(0), up: Array(40).fill(0)};
let lastSample = -1000;
function sample() {
  if (performance.now() - lastSample < 850) return;
  lastSample = performance.now();
  for (const dir of ['down','up']) {
    const data = historyData[dir];
    data.shift(); data.push(state[dir]);
    const max = Math.max(...data,1);
    const points = data.map((n,i)=>`${i/39*120},${31-n*27/max}`).join(' ');
    html($('#'+dir+'Graph'), `<defs><linearGradient id="g${dir}" x1="0" x2="0" y1="0" y2="1">
      <stop stop-color="currentColor" stop-opacity=".32"/><stop offset="1" stop-color="currentColor" stop-opacity=".01"/>
      </linearGradient></defs>
      <path d="M0 7H120M0 19H120" stroke="currentColor" stroke-opacity=".13" stroke-dasharray="2 4"/>
      <polygon points="0,34 ${points} 120,34" fill="url(#g${dir})"/>
      <polyline points="${points}" fill="none" stroke="currentColor" stroke-opacity=".77" stroke-width="1.5" stroke-linejoin="round"/>
      <circle cx="120" cy="${31-state[dir]*27/max}" r="2.3" fill="currentColor"/>`);
  }
}
let commit, folder, pending, editing, detailId, menuId;
let opening = false;
async function openNext() {
  if (pending || opening || modal.open) return;
  opening = true;
  try { preview(await rpc('next')); }
  finally { opening = false; }
}

function closeDialog() {
  if (pending) { pending = null; rpc('cancel'); }
  modal.close();
}
function dialog(title, content, action, onSubmit, options = {}) {
  menu.hidden = true;
  commit = onSubmit;
  modal.classList.toggle('add-torrent',!!options.addTorrent);
  modal.innerHTML = `<form method="dialog">
    <h2>${title}</h2>${tool('cancel','Закрыть','x','cancel')}
    ${content}<div id="problem" role="alert"></div><div class="end">
    ${options.extra || ''}${btn('cancel','Отмена')}${btn('submit',action,'',options.danger ? 'danger' : 'primary')}</div></form>`;
  modal.querySelectorAll('button').forEach(b=>b.type = b.dataset.cmd === 'submit' ? 'submit' : 'button');
  if (!modal.open) modal.showModal();
  modal.scrollTop = 0;
  const input = modal.querySelector('input[type=text]') || modal.querySelector('[data-cmd=submit]');
  input.focus({preventScroll:true});
  if (input.select) input.select();
}
modal.addEventListener('cancel', e=>{ e.preventDefault(); closeDialog(); });
modal.addEventListener('submit', async e=>{
  e.preventDefault();
  const form = e.target;
  const confirm = form.querySelector('[type=submit]');
  if (confirm.disabled) return;
  confirm.disabled = true;
  $('#problem').textContent = '';
  try {
    await commit();
    if (form.isConnected) closeDialog();
  } catch (error) { report(error); }
  finally { confirm.disabled = false; }
});

function folderBtn(path, selectable = false) {
  folder = path;
  const choice = `<div class="destination" role="group" aria-label="Куда сохранить">
    <span>Куда сохранить</span>
    <div class="modes">
      ${btn('defaultFolder','По умолчанию','','','aria-pressed="true"')}
      ${btn('otherFolder','Другая папка','','','aria-pressed="false"')}
    </div></div>`;
  return `${selectable ? choice : '<span class="label">Папка загрузки</span>'}${btn('folder',
    `<span id="folder" class="truncate" title="${esc(path)}">${esc(path)}</span>${icon('chevron-right')}`,
    'folder-open','folder','aria-label="Выбрать папку загрузки"')}`;
}

function setFolder(path) {
  if (!path) return;
  folder = path;
  $('#folder').title = $('#folder').textContent = path;
  if (!pending) return;
  const isDefault = folder === state.settings.folder;
  if (!isDefault) pending.otherFolder = folder;
  $('[data-cmd=defaultFolder]').setAttribute('aria-pressed', isDefault);
  $('[data-cmd=otherFolder]').setAttribute('aria-pressed', !isDefault);
  renderSpace();
}

function renderSpace() {
  const el = $('#space');
  if (!el) return;
  const disk = folder === state.settings.folder ? state.disk : state.alternateDisk;
  if (!disk) {
    html(el, `<div class="space-note">${icon('circle-alert')}Не удалось узнать свободное место в этой папке.</div>`);
    return;
  }
  const {name, free, total} = disk;
  const amount = pending.selectedBytes;
  const known = amount !== null;
  const used = total - free;
  const shortage = known && amount > free;
  const left = Math.max(0,free - (amount ?? 0));
  const legend = (key, label, value) => `<div class="${key}"><span>${label}</span><b>${value}</b></div>`;
  const fragment = (key, bytes) => bytes > 0
    ? `<i class="${key}" style="flex-grow:${bytes/total}"></i>` : '';
  const note = !known ? 'Остаток можно рассчитать, когда известен размер торрента.' :
    shortage ? 'Выберите другой диск или уменьшите объём загрузки.' : '';
  html(el, `<div class="space-header">${icon('hard-drive')}<b class="truncate">Диск ${esc(name)}</b>
      <span>Свободно ${size(free)} из ${size(total)}</span></div>
    <div class="space-bar" aria-hidden="true">${fragment('used', used)}
      ${fragment(shortage ? 'short' : 'incoming',Math.min(free,amount ?? 0))}
      ${fragment('remaining',left)}</div>
    <div class="space-values">
      ${legend('used','Занято',size(used))}
      ${legend('incoming','Загрузка',known ? size(amount) : 'Неизвестно')}
      ${shortage ? legend('short','Не хватит',size(amount-free)) : legend('remaining','Останется',known ? size(left) : '—')}
    </div>
    ${note ? `<div class="space-note ${shortage ? 'danger-text' : ''}">${icon(shortage ? 'circle-alert' : 'info')}${note}</div>` : ''}`);
}
function categorySelect(value) {
  return `<label>Категория<select id="category"><option value="">Без категории</option>
    ${state.categories.map(c=>`<option ${c===value?'selected':''}>${esc(c)}</option>`).join('')}</select></label>`;
}
function checkbox(id, checked, text) {
  return `<label class="check"><input id="${id}" type="checkbox" ${checked ? 'checked' : ''}>${text}</label>`;
}
function fileList(files, selectable) {
  if (!files?.length) return '';
  return `<details><summary>Файлы (${files.length})</summary>
    ${selectable && files.length > 1 ? checkbox('allFiles',true,'Выбрать все') : ''}
    <div class="filelist">
    ${files.map((f,i)=>`<label>${selectable ? `<input type="checkbox" checked value="${i}">` : ''}
    <span class="truncate" title="${esc(f.name)}">${esc(f.name)}</span>
    <small>${size(f.size)}${selectable ? '' : f.skipped ? ' · пропущен' : ' · '+format(f.progress)+'%'}</small></label>`).join('')}
    </div></details>`;
}
function preview(source) {
  if (!source) return;
  pending = { selectedBytes: source.files || source.size > 0 ? source.size : null, otherFolder: null };
  dialog('Добавить торрент',`<div class="add-body">
    <p class="source-name" title="${esc(source.name)}"><b>${esc(source.name)}</b></p>
    <p id="chosenSize">${pending.selectedBytes === null ? 'Размер станет известен после получения метаданных.' : size(source.size)}</p>
    ${fileList(source.files,true)}${folderBtn(state.settings.folder,true)}
    <section id="space" aria-label="Место на диске" aria-live="polite"></section>
    ${categorySelect(category)}
    ${checkbox('start',true,'Начать загрузку сразу')}
    <div class="hint">${state.settings.seed ? 'После загрузки начнётся раздача.' : 'После загрузки торрент встанет на паузу.'}</div></div>`,
    'Добавить', async ()=>{
      const excluded = [...modal.querySelectorAll('.filelist input:not(:checked)')].map(el=>Number(el.value));
      const id = await rpc('add',{id:source.id, folder, category:$('#category').value,
        paused:!$('#start').checked, excluded});
      pending = null;
      reset();
      selected = id;
      renderQueue();
      document.getElementById('t-'+id)?.scrollIntoView({block:'nearest'});
      toast('Торрент добавлен');
    }, {addTorrent:true});
  renderSpace();
  if (source.files) {
    const boxes = [...modal.querySelectorAll('.filelist input')];
    const all = $('#allFiles');
    const update = () => {
      const chosen = boxes.filter(box => box.checked);
      const chosenSize = chosen.reduce((sum,box) => sum + source.files[box.value].size, 0);
      pending.selectedBytes = chosenSize;
      renderSpace();
      $('#chosenSize').textContent = `Выбрано ${chosen.length} из ${boxes.length} · ${size(chosenSize)}`;
      modal.querySelector('[type=submit]').disabled = !chosen.length;
      if (all) {
        all.checked = chosen.length === boxes.length;
        all.indeterminate = chosen.length > 0 && !all.checked;
      }
    };
    $('.filelist').addEventListener('change', update);
    if (all) all.addEventListener('change', () => {
      boxes.forEach(box => box.checked = all.checked);
      update();
    });
  }
}
function magnet(value = '') {
  dialog('Добавить magnet-ссылку',`<input id="magnet" type="text" value="${esc(value)}"
    placeholder="magnet:?xt=urn:btih:…" aria-label="Magnet-ссылка" maxlength="65536" required>`,
    'Далее',async ()=>preview(await rpc('magnet',{value:$('#magnet').value})));
}
function settings() {
  const s = state.settings;
  const limit = (key, title) => `<label>${title}, КиБ/с<input id="${key}" type="number" min="0"
    max="2000000" step="1" required value="${s[key]}"></label>`;
  dialog('Настройки',`${folderBtn(s.folder)}
    <div class="pair">${limit('download','Загрузка')}${limit('upload','Отдача')}</div>
    <p class="hint">0 — без ограничения скорости</p>
    ${checkbox('seed',s.seed,'Продолжать раздачу после загрузки')}
    ${checkbox('light',s.light,'Светлая тема')}
    ${checkbox('compact',s.compact,'Компактный список')}
    ${checkbox('explorer',state.explorerEnabled,'Показывать «Открыть в DriftTorrent» для .torrent в Проводнике')}
    <p class="hint" style="margin-top:18px">Крестик скрывает окно. Чтобы выйти, нажмите правой кнопкой на значок DriftTorrent в трее и выберите «Выйти из DriftTorrent».</p>
    <p class="hint">DriftTorrent 0.2.0 · MonoTorrent 3.0.2</p>`,
    'Сохранить',async ()=>{
      await rpc('settings',{explorerEnabled:$('#explorer').checked, settings:{folder, download:+$('#download').value, upload:+$('#upload').value,
        light:$('#light').checked, compact:$('#compact').checked, seed:$('#seed').checked}});
      toast('Настройки сохранены');
    });
}
function editCategory(name = '') {
  editing = name;
  dialog(name ? 'Изменить категорию' : 'Новая категория',
    `<input type="text" id="catName" value="${esc(name)}" placeholder="Название категории" aria-label="Название" maxlength="32" required>`,
    name ? 'Сохранить' : 'Создать',async ()=>{
      const newName = $('#catName').value.trim();
      if (!newName) throw new Error('Введите название категории.');
      await rpc('category',{oldName:name,newName});
      if (name && category === name) { category = newName; render(); }
    }, {extra:name ? btn('removeCategory','Удалить','trash-2','danger-text') : ''});
}
async function details(id) {
  const r = state.rows.find(x=>x.id===id);
  if (!r) return;
  detailId = id;
  const files = await rpc('files',{id});
  dialog('Сведения о торренте',`<p><b>${esc(r.name)}</b></p>
    <p>${esc(r.folder)}</p><p class="hash">${r.id}</p>
    ${r.error ? `<p class="danger-text">${esc(r.error)}</p>` : ''}
    <div class="facts">
      Состояние<b>${statuses[r.status][0]} · ${format(r.progress)}%</b>
      Размер<b>${r.size ? size(r.size) : 'Неизвестен'}</b>
      Отдано<b>${size(r.uploaded)}</b>
      Пиры / сиды<b>${r.peers} / ${r.seeds}</b>
      Добавлен<b>${new Date(r.added).toLocaleString('ru-RU')}</b>
    </div>${fileList(files,false)}${categorySelect(r.category)}`,
    'Готово',()=>rpc('move',{id,category:$('#category').value}),
    {extra:btn('remove','Удалить','trash-2','danger-text')});
}
function remove(id) {
  const r = state.rows.find(x=>x.id===id);
  if (!r) return;
  dialog('Убрать торрент из списка?', `<p><b>${esc(r.name)}</b></p>
    <p style="margin-top:10px">Загруженные файлы останутся на диске.</p>`,
    'Убрать',async ()=>{await rpc('remove',{id});toast('Торрент убран из списка');},{danger:true});
}

function popup(el, items, id = '') {
  const anchor = el.getBoundingClientRect ? el.getBoundingClientRect() : {right:el.clientX,bottom:el.clientY};
  menuId = id;
  menu.innerHTML = items.join('');
  menu.hidden = false;
  menu.style.left = Math.max(6,Math.min(innerWidth-menu.offsetWidth-8,
    anchor.right-(el.getBoundingClientRect ? menu.offsetWidth : 0)))+'px';
  menu.style.top = Math.max(6,Math.min(innerHeight-menu.offsetHeight-8,anchor.bottom+6))+'px';
}
function itemMenu(el,id) {
  const r = state.rows.find(x=>x.id===id);
  popup(el,[
    btn('details','Сведения и файлы','info'),
    btn('open','Показать в папке','folder-open'),
    ['paused','error'].includes(r.status) ? btn('resume','Запустить','play') : btn('pause','Приостановить','pause'),
    '<hr>',btn('remove','Убрать из списка','trash-2','danger-text')
  ],id);
}
function reset() {
  category = selected = search.value = '';
  active = 'all';
  render();
}
search.addEventListener('input', renderQueue);
document.addEventListener('contextmenu', e=>{
  e.preventDefault();
  const cat = e.target.closest('[data-cmd=category]');
  const row = e.target.closest('.row');
  if (cat) editCategory(state.categories[cat.dataset.index]);
  if (row) itemMenu(e,row.dataset.id);
});
document.addEventListener('pointerdown', e=>{
  if (!menu.contains(e.target)) menu.hidden = true;
});
window.addEventListener('blur', ()=>menu.hidden = true);
window.addEventListener('resize', ()=>menu.hidden = true);
document.addEventListener('dblclick', e=>{
  const row = e.target.closest('.row');
  if (row && !e.target.closest('button')) details(row.dataset.id);
});
document.addEventListener('click', async e=>{
  const el = e.target.closest('button');
  const row = e.target.closest('.row');
  if (row) { selected = row.dataset.id; renderQueue(); }
  if (!el) return;
  const cmd = el.dataset.cmd;
  const id = row?.dataset.id || (menu.contains(el) ? menuId : detailId);
  if (menu.contains(el)) menu.hidden = true;
  if (['min','max','close'].includes(cmd)) return rpc('window',{action:cmd});
  if (!state) return;
  switch (cmd) {
    case 'clear': search.value=''; search.focus(); renderQueue(); break;
    case 'reset': reset(); break;
    case 'filter': category=''; active=el.dataset.key; search.value=''; render(); break;
    case 'category': category=state.categories[el.dataset.index]; active='category'; search.value=''; render(); break;
    case 'newCategory': editCategory(); break;
    case 'removeCategory':
      dialog('Удалить категорию?',`<p>Торренты из категории «${esc(editing)}» останутся в общем списке.</p>`,
        'Удалить',async ()=>{await rpc('category',{oldName:editing,newName:''});reset();},{danger:true});
      break;
    case 'settings': settings(); break;
    case 'sort':
      popup(el,Object.entries(sorters).map(([key,[name]])=>btn('order',name,sort===key?'check':'',
        sort===key?'accent':'',`data-key="${key}"`)));
      break;
    case 'order': sort=el.dataset.key; renderQueue(); break;
    case 'layout': await rpc('settings',{settings:{...state.settings,compact:!state.settings.compact}}); break;
    case 'more':
      popup(el,[btn('pauseAll','Приостановить все','pause','',state.rows.some(r=>r.status!=='paused')?'':'disabled'),
        btn('resumeAll','Возобновить все','play','',state.rows.some(r=>r.status==='paused')?'':'disabled')]);
      break;
    case 'addMenu':
      popup(el,[btn('pick','Открыть файл <small>Ctrl O</small>','folder-open'),
        btn('magnet','Magnet-ссылка <small>Ctrl M</small>','magnet')]);
      break;
    case 'pick': preview(await rpc('pick')); break;
    case 'magnet': magnet(); break;
    case 'defaultFolder': setFolder(state.settings.folder); break;
    case 'otherFolder':
      if (pending.otherFolder && folder !== pending.otherFolder) setFolder(pending.otherFolder);
      else setFolder(await rpc('folder',{folder}));
      break;
    case 'folder': setFolder(await rpc('folder',{folder})); break;
    case 'cancel': closeDialog(); break;
    case 'open': case 'pause': case 'resume': case 'pauseAll': case 'resumeAll': await rpc(cmd,{id}); break;
    case 'itemMenu': itemMenu(el,id); break;
    case 'details': await details(id); break;
    case 'remove': remove(id); break;
  }
});
document.addEventListener('keydown', e=>{
  if (modal.open || !state) return;
  if (e.key === 'Escape') { menu.hidden=true; search.value=''; search.blur(); selected=''; renderQueue(); }
  if (e.ctrlKey) {
    if (e.code === 'KeyF') { e.preventDefault(); search.focus(); search.select(); }
    if (e.code === 'KeyO') { e.preventDefault(); rpc('pick').then(preview); }
    if (e.code === 'KeyM') { e.preventDefault(); magnet(); }
    if (e.code === 'Comma') { e.preventDefault(); settings(); }
  }
  if (e.target.closest('input,button,select')) return;
  const id = e.target.closest('.row')?.dataset.id || selected;
  const r = state.rows.find(x=>x.id===id);
  if (!r || e.repeat) return;
  if (e.key === 'Delete') remove(id);
  if (e.key === 'Enter') details(id);
  if (e.code === 'Space') {
    e.preventDefault();
    rpc(['paused','error'].includes(r.status)?'resume':'pause',{id});
  }
});
document.addEventListener('paste',e=>{
  if (modal.open || !state || e.target.closest('input')) return;
  const text = e.clipboardData.getData('text').trim();
  if (/^magnet:/i.test(text)) magnet(text);
});
window.addEventListener('dragover',e=>{
  e.preventDefault();
  if (!modal.open && state) $('#drop').hidden = false;
});
window.addEventListener('dragleave',e=>{if (!e.relatedTarget) $('#drop').hidden=true;});
window.addEventListener('drop', async e=>{
  e.preventDefault();
  $('#drop').hidden = true;
  if (modal.open || !state) return;
  const files = e.dataTransfer.files;
  if (!files.length) {
    const text = e.dataTransfer.getData('text').trim();
    if (/^magnet:/i.test(text)) magnet(text);
    else toast('Перетащите .torrent-файл или magnet-ссылку');
    return;
  }
  if (files.length !== 1 || !files[0].name.toLowerCase().endsWith('.torrent') || files[0].size>16*1024*1024)
    return toast('Перетащите один .torrent-файл размером до 16 МБ');
  const url = await new Promise((resolve,reject)=>{
    const reader = new FileReader();
    reader.onload=()=>resolve(reader.result);
    reader.onerror=()=>reject(new Error('Ошибка чтения файла'));
    reader.readAsDataURL(files[0]);
  });
  preview(await rpc('drop',{bytes:url.split(',')[1]}));
});
rpc('ready');
