'use strict';

// Everything from the library is set as text or as a checked address, never as markup.
const $ = id => document.getElementById(id);
const items = $('items'), status = $('status'), more = $('more'), viewer = $('viewer'), stage = $('stage');
const dock = $('dock'), audio = $('audio'), previews = $('previews');

// The page is at <device>/web/, the content at <device>/media/ and <device>/art/.
const link = relative => new URL('../' + relative, location.href).href;
const kindOf = item => item.folder ? 'folder' : item.mime.split('/')[0];
const placeholder = kind => 'icon-' + (['folder', 'audio', 'video', 'image'].includes(kind) ? kind : 'file') + '.svg';

function element(tag, properties, ...children) {
  const node = Object.assign(document.createElement(tag), properties);
  node.append(...children);
  return node;
}

function duration(seconds) {
  const h = Math.floor(seconds / 3600), m = Math.floor(seconds / 60) % 60, s = seconds % 60;
  return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0');
}

function size(bytes) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  while (bytes >= 1000 && unit < units.length - 1) { bytes /= 1000; unit++; }
  return bytes.toFixed(unit > 1 ? 1 : 0) + ' ' + units[unit];
}

function details(item) {
  if (item.folder) return item.count === undefined ? '' : item.count + (item.count === 1 ? ' entry' : ' entries');
  return [item.artist, item.seconds === undefined ? null : duration(item.seconds), item.resolution,
    item.size === undefined ? null : size(item.size)].filter(Boolean).join(', ');
}

function fileName(item) {
  const extension = /\.[a-z0-9]{1,8}$/i.exec(item.url);
  return item.title.replace(/[\\/:*?"<>|]/g, '_') + (extension ? extension[0] : '');
}

// Video frames are taken one at a time and the file is let go: a browser has only a few connections,
// and playing needs one of them.
let frames = [], framing = null;   // framing lets go of the running one and puts it back in the queue

// A decoder that has no picture yet gives one colour all over, green on many phones.
function blank(context, width, height) {
  const seen = new Set();
  for (let x = 1; x < 6; x++) {
    for (let y = 1; y < 6; y++) seen.add(context.getImageData(width * x / 6, height * y / 6, 1, 1).data.join());
  }
  return seen.size === 1;
}

function nextFrame() {
  if (framing || viewer.open || frames.length === 0) return;
  const job = frames.shift();
  const { url, image } = job;
  // In the page and playing, if muted: phones load and decode nothing for a video that is neither.
  const video = element('video', { muted: true, playsInline: true, preload: 'auto', className: 'grabber' });
  video.setAttribute('aria-hidden', 'true');
  const release = () => {
    if (framing !== stop) return false;
    clearTimeout(timer);
    video.onloadedmetadata = video.onseeked = video.onerror = null;
    video.pause();
    video.removeAttribute('src');
    video.load();
    video.remove();
    framing = null;
    return true;
  };
  // A phone may show no frame in time, above all for a tile scrolled away: later it often does.
  const done = retry => {
    if (!release()) return;
    if (retry && (job.tries = (job.tries || 0) + 1) < 3) frames.push(job);
    nextFrame();
  };
  // Does not go on: whoever stops it wants the connection.
  const stop = () => { if (release()) frames.unshift(job); };
  framing = stop;
  const draw = () => {
    if (framing !== stop) return;
    let taken = false;
    if (video.videoWidth) {
      const canvas = element('canvas', { width: 400, height: Math.round(400 * video.videoHeight / video.videoWidth) });
      const context = canvas.getContext('2d');
      context.drawImage(video, 0, 0, canvas.width, canvas.height);
      // Put in place of the icon: an address made from the canvas would be refused by the page's policy.
      taken = !blank(context, canvas.width, canvas.height);
      if (taken) image.replaceWith(canvas);
    }
    done(!taken);
  };
  // When time is up, whatever is there is taken.
  const timer = setTimeout(draw, 15000);
  video.onloadedmetadata = () => { video.currentTime = Math.min(5, (video.duration || 0) / 3); };
  video.onseeked = () => {
    video.onseeked = null;
    // Wait for a frame that was really shown; "seeked" alone can come before there is one.
    const shown = () => 'requestVideoFrameCallback' in video
      ? video.requestVideoFrameCallback(() => draw()) : setTimeout(draw, 300);
    shown();
    video.play().catch(() => setTimeout(draw, 300));
  };
  // A format the browser does not play: not tried again.
  video.onerror = () => done(false);
  image.parentElement.append(video);
  video.src = url;
}

const visible = new IntersectionObserver(entries => {
  for (const entry of entries) {
    if (!entry.isIntersecting) continue;
    visible.unobserve(entry.target);
    frames.push({ url: entry.target.dataset.video, image: entry.target });
  }
  nextFrame();
});

function preview(item) {
  const kind = kindOf(item);
  const image = element('img', { alt: '', loading: 'lazy', className: 'placeholder', src: placeholder(kind) });
  const show = url => {
    image.classList.remove('placeholder');
    image.onerror = () => { image.onerror = null; image.classList.add('placeholder'); image.src = placeholder(kind); };
    image.src = url;
  };
  if (previews.checked && !item.folder) {
    if (item.art) show(link(item.art));
    else if (kind === 'image') show(link(item.url));
    else if (kind === 'video') { image.dataset.video = link(item.url); visible.observe(image); }
  }
  return element('div', { className: 'art ' + kind }, image);
}

function card(item) {
  const title = element('p', { className: 'title', textContent: item.title, title: item.title });
  const info = element('p', { className: 'info', textContent: details(item) });
  if (item.folder) {
    const open = element('a', { className: 'folder', href: '#' + encodeURIComponent(item.id) },
      preview(item), title, info);
    return element('li', {}, open);
  }
  const kind = kindOf(item);
  const play = element('button', { type: 'button', className: 'action primary',
    textContent: kind === 'image' ? 'View' : 'Play', ariaLabel: (kind === 'image' ? 'View ' : 'Play ') + item.title });
  play.onclick = () => open(item);
  const download = element('a', { className: 'action', textContent: 'Download', href: link(item.url),
    download: fileName(item), ariaLabel: 'Download ' + item.title });
  return element('li', {}, preview(item), title, info, element('div', { className: 'actions' }, play, download));
}

function failed(container, item) {
  container.replaceChildren(element('p', { className: 'problem',
    textContent: 'This browser cannot show this file. Download it and open it with another program.' }),
    element('a', { className: 'action primary', textContent: 'Download', href: link(item.url),
      download: fileName(item) }));
}

function open(item) {
  const kind = kindOf(item);
  if (kind === 'audio') {
    dock.hidden = false;
    $('dock-title').textContent = item.artist ? item.title + ' by ' + item.artist : item.title;
    audio.onerror = () => {
      $('dock-title').textContent = 'This browser cannot play ' + item.title + '. Download it instead.';
    };
    audio.src = link(item.url);
    audio.play().catch(() => {});
    return;
  }
  if (framing) framing();
  audio.pause();
  $('viewer-title').textContent = item.title;
  Object.assign($('viewer-download'), { href: link(item.url), download: fileName(item) });
  const media = kind === 'image'
    ? element('img', { alt: item.title })
    : element('video', { controls: true, autoplay: true, playsInline: true });
  media.onerror = () => failed(stage, item);
  media.src = link(item.url);
  stage.replaceChildren(media);
  viewer.showModal();
}

$('viewer-close').onclick = () => viewer.close();
viewer.onclose = () => {
  const video = stage.querySelector('video');
  if (video) { video.onerror = null; video.removeAttribute('src'); video.load(); }
  stage.replaceChildren();
  nextFrame();
};
$('dock-close').onclick = () => {
  audio.onerror = null;
  audio.removeAttribute('src');
  audio.load();
  dock.hidden = true;
};

// Which folder is shown; an answer for another one is dropped.
let folder = '', shown = 0, wanted = 0;

async function load() {
  const request = ++wanted;
  more.hidden = true;
  status.textContent = 'Loading…';
  try {
    const response = await fetch('api/browse?id=' + encodeURIComponent(folder) + '&start=' + shown);
    if (request !== wanted) return;
    if (!response.ok) {
      status.textContent = response.status === 404
        ? 'This folder is not there any more.' : 'The server could not list this folder.';
      if (response.status === 404) $('path').replaceChildren(element('li', {},
        element('a', { href: '#0', textContent: 'Back to the start' })));
      return;
    }
    const page = await response.json();
    if (request !== wanted) return;
    if (shown === 0) {
      $('path').replaceChildren(...page.path.map((part, i) => element('li', {}, i === page.path.length - 1
        ? element('h1', { textContent: i === 0 ? 'Media library' : part.title })
        : element('a', { href: '#' + encodeURIComponent(part.id), textContent: i === 0 ? 'Media library' : part.title }))));
      items.replaceChildren();
    }
    items.append(...page.items.map(card));
    shown += page.items.length;
    more.hidden = page.items.length === 0 || shown >= page.total;
    status.textContent = page.total === 0 ? 'Nothing here yet. The server may still be reading its folders.' : '';
  } catch {
    if (request === wanted) status.textContent = 'The server does not answer. Reload the page to try again.';
  }
}

function show() {
  folder = decodeURIComponent(location.hash.slice(1)) || '0';
  shown = 0;
  visible.disconnect();
  if (framing) framing();
  frames = [];
  items.replaceChildren();
  if (viewer.open) viewer.close();
  load();
}

try { previews.checked = localStorage.getItem('previews') !== 'off'; } catch { /* storage may be blocked */ }
previews.onchange = () => {
  try { localStorage.setItem('previews', previews.checked ? 'on' : 'off'); } catch { /* as above */ }
  show();
};
more.onclick = load;
addEventListener('hashchange', show);
show();
