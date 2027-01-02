'use strict';

// Everything from the library is set as text or as a checked address, never as markup.
const $ = id => document.getElementById(id);
const items = $('items'), status = $('status'), more = $('more'), viewer = $('viewer'), stage = $('stage');
const dock = $('dock'), previews = $('previews');
// The dock's sound; for the visualizer it may be the other element, see use().
let audio = $('audio');

// The English text is the key, and what shows where a translation is missing (texts.js).
let language = setupLanguage;
try { language = localStorage.getItem('language') || setupLanguage; } catch { /* storage may be blocked */ }
if (!texts[language]) language = 'en';
// In one pass and by a function: a title may hold "$" or "{1}".
const tr = (english, ...values) => (texts[language][english] || english).replace(/\{(\d)\}/g, (all, i) => values[i] ?? all);

// The texts that stand in the page itself, once, before anything of the library is in it.
document.documentElement.lang = language;
document.title = tr(document.title);
const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
for (let node = walker.nextNode(); node; node = walker.nextNode()) {
  const text = node.data.trim();
  if (text) node.data = node.data.replace(text, () => tr(text));
}
for (const name of ['placeholder', 'aria-label']) {
  for (const node of document.querySelectorAll('[' + name + ']')) node.setAttribute(name, tr(node.getAttribute(name)));
}
// The server's own containers have English titles.
const titled = entry => ['folders', 'artists', 'albums'].includes(entry.id) ? tr(entry.title) : entry.title;

// The page is at <device>/web/, the content at <device>/media/ and <device>/art/.
// Stations and channels of a playlist have addresses of their own.
const isStream = item => /^https?:/i.test(item.url || '');
const link = relative => /^https?:/i.test(relative) ? relative : new URL('../' + relative, location.href).href;
const isHls = item => /mpegurl$/i.test(item.mime || '');
const kindOf = item => item.folder ? 'folder' : isHls(item) ? 'video' : item.mime.split('/')[0];
const placeholder = kind => 'icon-' + (['folder', 'up', 'audio', 'video', 'image'].includes(kind) ? kind : 'file') + '.svg';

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
  const digits = unit > 1 ? 1 : 0;
  return bytes.toLocaleString(language, { minimumFractionDigits: digits, maximumFractionDigits: digits, useGrouping: false })
    + ' ' + units[unit];
}

function details(item) {
  if (item.folder) return item.count === undefined ? '' : tr(item.count === 1 ? '{0} entry' : '{0} entries', item.count);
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
// Formats the browser was silent about and the server had a picture of: not waited for again.
const silentFormats = new Set();
// Whether the server keeps preview pictures: then video pictures are asked of it first. Null until it has said.
let saving = null;
fetch('api/previews', { signal: AbortSignal.timeout(5000) }).then(response => response.json())
  .then(told => {
    // Without ffmpeg there is no conversion to choose.
    $('conversion').closest('label').hidden = !told.converts;
    return told.save;
  }).catch(() => false)
  .then(save => { saving = save; nextFrame(); });
const format = url => url.slice(url.lastIndexOf('.') + 1).toLowerCase();

// A decoder that has no picture yet gives one colour all over, green on many phones.
function blank(context, width, height) {
  const seen = new Set();
  for (let x = 1; x < 6; x++) {
    for (let y = 1; y < 6; y++) seen.add(context.getImageData(width * x / 6, height * y / 6, 1, 1).data.join());
  }
  return seen.size === 1;
}

function nextFrame() {
  if (saving === null || framing || viewer.open || frames.length === 0) return;
  const job = frames.shift();
  const { url, image } = job;
  if (job.server || (!job.local && (saving || silentFormats.has(format(url))))) return serverFrame(job);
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
    if (retry === undefined) return nextFrame();
    if (retry && (job.tries = (job.tries || 0) + 1) < 3) frames.push(job);
    else { job.server = true; frames.unshift(job); }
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
    if (taken) return done();
    // Not even the length after all this time: most likely a format the browser says nothing about. The server
    // is asked at once, so that the pictures behind this one do not wait.
    if (!video.readyState && !job.silent) { job.silent = true; return done(false); }
    done(true);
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

// For what the browser cannot read, or shows as one colour only: the server takes the picture, if it has
// ffmpeg. In the same queue, so that such pictures do not take all the connections.
function serverFrame(job) {
  const picture = element('img', { alt: '' });
  const release = () => {
    if (framing !== stop) return false;
    clearTimeout(timer);
    picture.onload = picture.onerror = null;
    framing = null;
    return true;
  };
  const stop = () => { if (release()) { picture.removeAttribute('src'); frames.unshift(job); } };
  const missed = () => {
    if (!release()) return;
    picture.removeAttribute('src');
    job.server = true;
    // The server may only have been busy or out of reach: once more, behind the others.
    if (!job.asked) { job.asked = true; frames.push(job); }
    // It has none, and the browser was only slow or was not asked at all: one try there.
    else if ((job.silent || saving) && !job.local) { job.local = true; job.server = false; frames.push(job); }
    nextFrame();
  };
  framing = stop;
  // No answer at all must not hold up the pictures behind this one.
  const timer = setTimeout(missed, 45000);
  picture.onload = () => {
    if (!release()) return;
    if (job.silent) silentFormats.add(format(job.url));
    job.image.replaceWith(picture);
    nextFrame();
  };
  picture.onerror = missed;
  // An address of its own for the second try: a browser may tie it to the first one, which never answers.
  picture.src = 'api/thumb?id=' + encodeURIComponent(job.id) + (job.asked ? '&again=1' : '');
}

const visible = new IntersectionObserver(entries => {
  for (const entry of entries) {
    if (!entry.isIntersecting) continue;
    visible.unobserve(entry.target);
    frames.push({ url: entry.target.dataset.video, id: entry.target.dataset.id, image: entry.target });
  }
  nextFrame();
});

function preview(item) {
  // The way one folder up has an arrow of its own, not the shape of a folder.
  const kind = item.up ? 'up' : kindOf(item);
  const image = element('img', { alt: '', loading: 'lazy', className: 'placeholder', src: placeholder(kind) });
  // One address after the other, the icon when none of them gives a picture.
  let again = true;
  const show = (url, ...others) => {
    image.classList.remove('placeholder');
    image.onerror = () => {
      if (others.length) return show(...others);
      // A picture that failed once may only have met a busy server or a sleeping network.
      if (again) { again = false; return setTimeout(() => { image.src = url; }, 3000); }
      image.onerror = null;
      image.classList.add('placeholder');
      image.src = placeholder(kind);
    };
    image.src = url;
  };
  // A channel has the logo its playlist names; a picture would have to be taken from the running broadcast.
  if (previews.checked && !item.folder) {
    if (item.art) {
      // A logo is shown whole, and its host need not learn who asks.
      if (isStream(item)) { image.classList.add('logo'); image.referrerPolicy = 'no-referrer'; }
      show(link(item.art));
    }
    else if (isStream(item)) { /* the icon stays */ }
    // A small one from the server if it can make one, else the photo itself.
    else if (kind === 'image') show('api/thumb?id=' + encodeURIComponent(item.id), link(item.url));
    else if (kind === 'video') { Object.assign(image.dataset, { video: link(item.url), id: item.id }); visible.observe(image); }
  }
  const art = element('div', { className: 'art ' + kind }, image);
  if (kind === 'video' || kind === 'image') art.ondblclick = () => { enqueue(item); open(item); fullScreen(); };
  // Music and radio play in the dock: twice on what is sounding there stops it, on another one changes to it.
  if (kind === 'audio') art.ondblclick = () => {
    if (sounding === item.id && !audio.paused && !audio.error) return $('dock-close').click();
    enqueue(item);
    open(item);
    showMusic();
  };
  return art;
}

function card(item) {
  const title = element('p', { className: 'title', textContent: titled(item), title: titled(item) });
  const info = element('p', { className: 'info', textContent: details(item) });
  if (item.folder) {
    const open = element('a', { className: 'folder', href: '#' + encodeURIComponent(item.id) },
      preview(item), title, info);
    if (item.up) open.ariaLabel = tr('One folder up');
    return element('li', {}, open, ...(item.playlist ? [deleteButton(item)] : []));
  }
  const kind = kindOf(item);
  const play = element('button', { type: 'button', className: 'action primary',
    textContent: tr(kind === 'image' ? 'View' : 'Play'),
    ariaLabel: tr(kind === 'image' ? 'View {0}' : 'Play {0}', item.title) });
  play.onclick = () => { enqueue(item); open(item); if (kind === 'audio') showMusic(); };
  // There is nothing to download of a broadcast.
  if (isStream(item)) return element('li', {}, preview(item), title, info, element('div', { className: 'actions' }, play));
  const remove = deleteButton(item);
  const download = element('a', { className: 'action', textContent: tr('Download'), href: link(item.url),
    download: fileName(item), ariaLabel: tr('Download {0}', item.title) });
  return element('li', {}, preview(item), title, info, element('div', { className: 'actions' }, play, download, remove));
}

function failed(container, item, text) {
  const video = container.querySelector('video');
  if (video) { stopConverted(video); video.onerror = null; video.removeAttribute('src'); video.load(); }
  container.replaceChildren(element('p', { className: 'problem',
    textContent: (crowded ? crowdedText() : text) || (isStream(item) ? tr('{0} cannot be played.', item.title)
      : tr('This browser cannot show this file. Download it and open it with another program.')) }),
    ...(isStream(item) ? [] : [element('a', { className: 'action primary', textContent: tr('Download'), href: link(item.url),
      download: fileName(item) })]));
}

// Tells the server which conversion is this page's own, so that seeking does not count twice.
const viewerId = Math.random().toString(36).slice(2);
// Ends what was set up for the viewer's video or the dock's sound: a conversion or hls.js.
const endings = new Map();

// Set while the server serves as many devices as it may: nothing else is worth saying about a failure then.
let crowded = false;
const crowdedText = () => tr('The server is used by too many devices. Try again later.');

async function info(item) {
  // Twice: a request that never gets an answer would leave the player empty for good.
  for (let tries = 0; tries < 2; tries++) {
    try {
      const response = await fetch('api/info?id=' + encodeURIComponent(item.id) + '&viewer=' + viewerId,
        { signal: AbortSignal.timeout?.(30000) });
      crowded = !!response.headers.get('X-Busy');
      return response.ok ? await response.json() : null;
    } catch { /* no answer: once more */ }
  }
  return null;
}

function stopConverted(media) {
  const end = endings.get(media);
  endings.delete(media);
  if (end) end();
}

// Of the whole stage, so that the page's own controls stay. Only from a click: browsers insist.
function fullScreen() {
  if (document.fullscreenElement) document.exitFullscreen();
  else stage.requestFullscreen?.()?.catch(() => {});
}

// Twice on the picture, there and back. Instead of what a video would do by itself, which leaves the controls behind.
stage.addEventListener('dblclick', event => {
  // The pictures of the chapter bar are buttons.
  if (event.target.closest('.controls')) return;
  // A message in place of the picture has to lead back out of full screen too.
  if (!event.target.matches('video, img') && !(document.fullscreenElement && stage.querySelector('.problem'))) return;
  event.preventDefault();
  fullScreen();
});

// In full screen the page's controls show up on a click or a key and go after the last action, two seconds after it
// unless set otherwise.
const hideChoices = [2, 3, 5, 10, 15, 30];
let idle = 0, hideSeconds = 2;
try { hideSeconds = Number(localStorage.getItem('hideSeconds')) || 2; } catch { /* storage may be blocked */ }
if (!hideChoices.includes(hideSeconds)) hideSeconds = 2;

function wake() {
  if (!document.fullscreenElement) return;
  stage.classList.add('awake');
  clearTimeout(idle);
  // Not from under a finger that holds the bar still.
  idle = setTimeout(() => stage.querySelector('.controls :active, .strip :focus-visible') ? wake()
    : stage.classList.remove('awake'), hideSeconds * 1000);
}

stage.addEventListener('click', wake);
addEventListener('keydown', wake);
// Moving or dragging keeps them, but does not bring them up.
for (const action of ['pointermove', 'pointerup', 'input', 'scroll', 'wheel']) {
  // Caught on the way down: scrolling the chapter bar does not bubble up.
  stage.addEventListener(action, () => { if (stage.classList.contains('awake')) wake(); }, { capture: true, passive: true });
}

// Firefox keeps clicks on a video's controls to itself: on a double click there it puts the video in full screen on
// top of the stage, and on the next one takes only that away. Meant is leaving, so both go.
let filling = null, leaving = false;

document.addEventListener('fullscreenchange', () => {
  const now = document.fullscreenElement;
  if (filling === stage && now?.tagName === 'VIDEO') leaving = true;
  filling = now;
  if (leaving && now) document.exitFullscreen();
  else leaving = false;
  for (const button of document.querySelectorAll('.full')) button.ariaPressed = String(!!document.fullscreenElement);
  clearTimeout(idle);
  stage.classList.remove('awake');
  wake();
  // In full screen a phone may turn the page even when its rotation is locked. Elsewhere it cannot be asked for,
  // and there the page follows the phone's own setting anyway. Refused by computers and Safari.
  if (document.fullscreenElement) screen.orientation?.lock?.('any').catch(() => {});
});

const trackName = (track, fallback) => (track.title || fallback) + (track.language ? ' (' + track.language + ')' : '');

// The places of the chapter bar: the film's chapters, else one every five minutes.
function marks(about) {
  const end = about?.seconds;
  if (!end) return [];
  const chapters = (about.chapters || []).filter(chapter => chapter.start < end);
  if (chapters.length > 1) return chapters;
  return end > 300 ? Array.from({ length: Math.ceil(end / 300) }, (_, i) => ({ start: i * 300 })) : [];
}

// A button with a picture for each place, shown in full screen. The pictures are asked for one after the other while
// the film plays, those around the current place first.
function chapterBar(media, item, places, position, jump) {
  const entries = places.map(({ start, title }) => {
    const image = element('img', { alt: '' });
    const name = duration(Math.floor(start)) + (title ? ' ' + title : '');
    const button = element('button', { type: 'button', title: name }, image, element('span', { textContent: name }));
    // Without the focus the bar goes again like the rest of the controls.
    button.onclick = () => { jump(start); button.blur(); };
    return { start, image, button };
  });
  const track = element('div', { className: 'track' }, ...entries.map(entry => entry.button));
  // The arrows shift the places without a scroll bar, by about what is in view.
  const arrow = (way, sign, label) => {
    const button = element('button', { type: 'button', className: 'shift', textContent: sign, ariaLabel: label,
      title: label });
    button.onclick = event => {
      track.scrollBy({ left: way * track.clientWidth * .8,
        behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
      // Without the focus the bar goes again like the rest; a key keeps it.
      if (event.detail) button.blur();
    };
    return button;
  };
  const back = arrow(-1, '‹', tr('Earlier chapters')), on = arrow(1, '›', tr('Later chapters'));
  const strip = element('div', { className: 'strip', role: 'group', ariaLabel: tr('Chapters') }, back, track, on);
  // Only where not all fit. Their room stays while they do, so that nothing moves at the ends.
  const arrows = () => {
    const more = track.scrollWidth - track.clientWidth;
    back.hidden = on.hidden = more < 2;
    back.disabled = track.scrollLeft < 2;
    on.disabled = track.scrollLeft > more - 2;
  };
  track.onscroll = arrows;
  const toggle = element('button', { type: 'button', className: 'strip-toggle', textContent: tr('Chapters'),
    ariaExpanded: 'false' });
  let current = -1, loading = null, waiting = false, over = false;
  const center = () => {
    const button = entries[current]?.button;
    // Measured without the arrows first: with them there the places may fit no longer.
    back.hidden = on.hidden = track.scrollWidth <= strip.clientWidth;
    if (button) track.scrollLeft = button.offsetLeft - (track.clientWidth - button.offsetWidth) / 2;
    arrows();
  };
  const mark = () => {
    const at = position() + .5;
    const now = Math.max(0, entries.findLastIndex(entry => entry.start <= at));
    if (now === current) return;
    entries[current]?.button.removeAttribute('aria-current');
    current = now;
    entries[now].button.setAttribute('aria-current', 'true');
    // Not from under someone who is going through them.
    if (!strip.matches(':focus-within')) center();
  };
  const next = () => {
    if (loading || waiting || over) return;
    mark();
    let best = null;
    entries.forEach((entry, i) => {
      if (!entry.image.src && (!best || Math.abs(i - current) < best.away)) best = { entry, away: Math.abs(i - current) };
    });
    if (!best) return;
    const { image, start } = best.entry;
    loading = image;
    image.onload = image.onerror = () => { loading = null; next(); };
    // A little into it: a chapter often begins in black.
    image.src = 'api/thumb?id=' + encodeURIComponent(item.id) + '&at=' + Math.floor(start + 2);
  };
  const playing = () => { waiting = false; next(); };
  // A film that has to wait for the disk is not asked to share it.
  const stalled = () => { waiting = true; };
  const shown = () => requestAnimationFrame(center);
  toggle.onclick = () => { toggle.ariaExpanded = String(strip.classList.toggle('open')); shown(); };
  media.addEventListener('playing', playing);
  media.addEventListener('waiting', stalled);
  media.addEventListener('timeupdate', mark);
  document.addEventListener('fullscreenchange', shown);
  const end = () => {
    over = true;
    media.removeEventListener('playing', playing);
    media.removeEventListener('waiting', stalled);
    media.removeEventListener('timeupdate', mark);
    document.removeEventListener('fullscreenchange', shown);
    // Gives up the picture on its way, and the server stops making it.
    loading?.removeAttribute('src');
  };
  return { strip, toggle, end };
}

const speeds = [.5, .75, 1, 1.25, 1.5, 2];

// What a browser's own controls offer beside playing, for a video in the page's controls: speed, picture-in-picture
// and playing on a device. Each only where the browser has it. Returns how to let go again.
function extras(media, controls, { film, direct }) {
  const undo = [];
  const listen = (name, run) => {
    media.addEventListener(name, run);
    undo.push(() => media.removeEventListener(name, run));
  };
  if (film) {
    const speed = element('select', { ariaLabel: tr('Speed'), title: tr('Speed') }, ...speeds.map(rate =>
      element('option', { value: rate, textContent: rate.toLocaleString(language) + '×' })));
    speed.value = media.defaultPlaybackRate;
    // Both: a new source, as after a jump, takes the default again.
    speed.onchange = () => { media.defaultPlaybackRate = media.playbackRate = Number(speed.value); };
    controls.append(speed);
  }
  const standard = !!document.pictureInPictureEnabled && !!media.requestPictureInPicture;
  if (standard || media.webkitSupportsPresentationMode?.('picture-in-picture')) {
    const button = element('button', { type: 'button', textContent: tr('Picture-in-picture') });
    const small = () => document.pictureInPictureElement === media || media.webkitPresentationMode === 'picture-in-picture';
    // The small window can be closed from outside.
    const tell = () => { button.ariaPressed = String(small()); button.disabled = !media.readyState; };
    button.onclick = () => {
      if (!standard) return media.webkitSetPresentationMode(small() ? 'inline' : 'picture-in-picture');
      if (small()) return document.exitPictureInPicture().catch(() => {});
      // Asked for first, while the click still counts; the full screen would stay behind, black.
      media.requestPictureInPicture()
        .then(() => { if (document.fullscreenElement) return document.exitFullscreen(); }).catch(() => {});
    };
    for (const name of ['enterpictureinpicture', 'leavepictureinpicture', 'webkitpresentationmodechanged',
      'loadedmetadata', 'emptied']) listen(name, tell);
    tell();
    // Closing the viewer must not leave the small window behind.
    undo.push(() => { if (document.pictureInPictureElement === media) document.exitPictureInPicture().catch(() => {}); });
    controls.append(button);
  }
  // A device fetches the film by its address: not one that is converted for this page.
  if (direct && film && (media.remote || media.webkitShowPlaybackTargetPicker)) {
    const button = element('button', { type: 'button', textContent: tr('Play on a device'), hidden: true });
    if (media.remote) {
      let watch;
      // Where the browser cannot keep looking, it can still ask when pressed.
      media.remote.watchAvailability(there => { button.hidden = !there; })
        .then(id => { watch = id; }, error => { button.hidden = error.name !== 'NotSupportedError'; });
      button.onclick = () => media.remote.prompt().catch(() => {});
      undo.push(() => { if (watch !== undefined) media.remote.cancelWatchAvailability(watch).catch(() => {}); });
    } else {
      listen('webkitplaybacktargetavailabilitychanged', event => { button.hidden = event.availability !== 'available'; });
      button.onclick = () => media.webkitShowPlaybackTargetPicker();
    }
    controls.append(button);
  }
  return () => undo.forEach(step => step());
}

// A converted stream has no length and cannot be sought in: the page keeps the time and asks for a new
// stream from wherever the viewer wants to be. It returns the controls for that. A file the browser plays
// itself ("direct") gets them too when it has subtitles, which the page draws itself, and on phones.
function converted(media, item, about, box, fail, direct = false, channel = null) {
  // Null for radio, TV and a server that converts nothing.
  about ||= {};
  // What played it before may have something of its own to end, as hls.js has.
  const before = endings.get(media);
  // 0 for a broadcast: there is no end to show and nowhere to go to.
  const length = () => {
    if (!direct) return about.seconds;
    const known = about.seconds || media.duration;
    // A station has no end, whatever the start of its stream says.
    return !isHls(item) && !(!box && isStream(item)) && Number.isFinite(known) ? known : 0;
  };
  let from = 0, track = 0;
  const playing = element('button', { type: 'button', textContent: tr('Pause') });
  const bar = element('input', { type: 'range', min: 0, value: 0, ariaLabel: tr('Position') });
  const time = element('span', { className: 'time' });
  const volume = element('input', { type: 'range', min: 0, max: 1, step: .05,
    value: media.volume, ariaLabel: tr('Volume') });
  // Named, so that it is not taken for the position.
  const loud = element('label', { className: 'volume' }, element('span', { textContent: tr('Volume') }), volume);
  const controls = element('div', { className: 'controls' }, playing, bar, time, loud);
  const tracks = !direct && about.tracks?.length > 1 ? element('select', { ariaLabel: tr('Audio track') },
    ...about.tracks.map((t, i) => element('option', { value: i, textContent: trackName(t, tr('Audio {0}', i + 1)) }))) : null;
  if (tracks) controls.append(tracks);
  // Only for a picture: the text of one subtitle track, fetched as a whole. Its times stay those of the film.
  let text = null, lines = [], drawn = [], timer = 0;
  // The page finds and draws the line itself: Firefox kept every line it had once shown, one below the other.
  const caption = element('div', { className: 'caption' });
  const draw = () => {
    // A channel's lines keep coming: hls.js adds them to the track chosen there.
    if (channel) {
      const chosen = [...media.textTracks].find(t => t.kind === 'subtitles' && t.mode === 'hidden');
      lines = [...chosen?.cues ?? []].sort((a, b) => a.startTime - b.startTime);
    }
    const at = from + media.currentTime;
    // Only the newest line counts: what began earlier ends where it begins.
    let newest;
    for (const line of lines) { if (line.startTime > at) break; newest = line; }
    const now = lines.filter(line => line.startTime === newest?.startTime && at < line.endTime);
    if (now.length === drawn.length && now.every((line, i) => line === drawn[i])) return;
    drawn = now;
    caption.replaceChildren(...now.map(line => element('div', {}, line.getCueAsHTML())));
  };
  const forget = () => {
    clearInterval(timer);
    text?.remove();
    text = null;
    lines = [];
    draw();
  };
  const offered = channel ? channel.subtitleTracks.map((s, i) => ({ track: i, title: s.name, language: s.lang }))
    : about.subtitles;
  const subtitles = box && offered?.length ? element('select', { ariaLabel: tr('Subtitles') },
    element('option', { value: '', textContent: tr('No subtitles') }),
    ...offered.map((s, i) => element('option', { value: s.track,
      textContent: trackName(s, tr('Subtitles {0}', i + 1)) }))) : null;
  if (subtitles) {
    controls.append(subtitles);
    box.append(caption);
  }
  const drop = box ? extras(media, controls, { film: !isStream(item), direct }) : null;
  // An iPhone can put no part of a page in full screen.
  if (box && document.fullscreenEnabled) {
    const full = element('button', { type: 'button', className: 'full', textContent: tr('Full screen'),
      ariaPressed: String(!!document.fullscreenElement) });
    full.onclick = fullScreen;
    controls.append(full);
  }
  const places = box && document.fullscreenEnabled && $('strip').checked ? marks(about) : [];
  let chapters = null;
  const position = () => Math.min(length() || (direct ? Infinity : media.duration), from + media.currentTime);
  const tell = at => {
    const end = length();
    time.textContent = duration(Math.floor(at)) + (end ? ' / ' + duration(Math.floor(end)) : '');
  };
  const measure = () => {
    const end = length();
    bar.hidden = !end;
    bar.max = Math.floor(end || 0);
  };
  measure();
  const go = at => {
    if (direct) return;
    from = Math.max(0, Math.min(at, about.seconds - 1));
    // A new source has no size until its start arrives, and the player would shrink meanwhile.
    if (media.videoWidth) {
      const { width, height } = media.getBoundingClientRect();
      Object.assign(media.style, { width: width + 'px', height: height + 'px' });
    }
    media.src = 'api/stream?id=' + encodeURIComponent(item.id) + '&viewer=' + viewerId + '&audio=' + track + '&start=' + from.toFixed(1)
      + (text ? '&exact=1' : '') + '&conversion=' + $('conversion').value;
    draw();
    media.play().catch(() => {});
    tell(from);
  };
  let dragging = false;
  bar.oninput = () => { dragging = true; tell(Number(bar.value)); };
  // Only on release: every new position is a new conversion.
  bar.onchange = () => { dragging = false; go(Number(bar.value)); };
  volume.oninput = () => { media.volume = Number(volume.value); };
  if (tracks) tracks.onchange = () => { track = Number(tracks.value); go(position()); };
  if (subtitles) subtitles.onchange = () => {
    forget();
    if (channel) {
      channel.subtitleTrack = subtitles.value ? Number(subtitles.value) : -1;
      if (subtitles.value) timer = setInterval(draw, 100);
      // Now without the track: takes the last line off the picture.
      draw();
      return;
    }
    if (!subtitles.value) return;
    text = element('track', { kind: 'subtitles', src: 'api/subtitles?id=' + encodeURIComponent(item.id)
      + '&track=' + subtitles.value });
    text.onload = () => { lines = [...text.track.cues].sort((a, b) => a.startTime - b.startTime); draw(); };
    media.append(text);
    // Hidden: loaded, and not drawn by the browser.
    text.track.mode = 'hidden';
    // Its own clock: the browser's events for lines cannot be relied on, and timeupdate is too coarse.
    timer = setInterval(draw, 100);
    // Again from here, so that the picture and the text's times agree.
    go(position());
  };
  if (direct) bar.onchange = () => { dragging = false; media.currentTime = Number(bar.value); draw(); };
  playing.onclick = () => media.paused ? media.play().catch(() => go(position())) : media.pause();
  media.onplay = () => { playing.textContent = tr('Pause'); };
  media.onpause = () => { playing.textContent = tr('Play'); };
  // Now the size at the new position counts.
  media.onloadedmetadata = () => { media.style.width = media.style.height = ''; };
  media.ontimeupdate = () => { if (!dragging) { bar.value = Math.floor(position()); tell(position()); } };
  // The server drops a stream that was not read for long: go on from there.
  let resumed = -1;
  const broken = async () => {
    // A paused viewer hears nothing by itself: pressing Play asks again.
    if (media.paused && media.currentTime > 0) return;
    const at = position();
    if (at > resumed + 5) { resumed = at; go(at); return; }
    const now = await info(item);
    if (endings.has(media)) fail(now?.busy
      ? tr('The server is already converting for others. Try again later, or download the file.')
      : tr('This file cannot be converted. Download it and open it with another program.'));
  };
  media.onended = () => {
    if (about.seconds - position() > 5) return broken();
    playing.textContent = tr('Play');
    ended(item);
  };
  media.onerror = async () => {
    // Nothing shown yet: trying again would not help.
    if (media.currentTime === 0 && resumed < 0) resumed = Infinity;
    broken();
  };
  if (places.length) {
    chapters = chapterBar(media, item, places, position, at => {
      if (!direct) return go(at);
      media.currentTime = at;
      draw();
    });
    controls.prepend(chapters.strip);
    controls.append(chapters.toggle);
  }
  endings.set(media, () => {
    chapters?.end();
    drop?.();
    media.onplay = media.onpause = media.ontimeupdate = media.onloadedmetadata = media.onended = media.onerror = null;
    media.ondurationchange = null;
    forget();
    caption.remove();
    controls.remove();
    before?.();
  });
  if (direct) {
    media.ondurationchange = measure;
    media.onended = () => { playing.textContent = tr('Play'); ended(item); };
    media.onerror = () => fail('');
    playing.textContent = media.paused ? tr('Play') : tr('Pause');
    tell(position());
  } else go(0);
  return controls;
}

// The visualizer of the dock's sound. Levels, bands and drawing follow the player's Spectrum.cs and Visualizer.cs:
// change both.
const visual = $('visual'), visualStage = $('visual-stage'), canvas = visual.querySelector('canvas');
// Not on an iPhone or iPad: sound that goes through Web Audio may stop there when the screen locks.
const canVisualize = !!window.AudioContext && !/iPad|iPhone|iPod/.test(navigator.userAgent)
  && !(navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
let visualKind = 'spectrum';
try { visualKind = localStorage.getItem('visualizer') || 'spectrum'; } catch { /* storage may be blocked */ }
const bands = 16, rows = 16;
const bars = new Float32Array(bands), peaks = new Float32Array(bands), held = new Float32Array(bands);
const rowsBefore = Array.from({ length: rows }, () => new Float32Array(bands));
let context = null, drawing = 0, drawn = 0, turned = 0, sinceRow = 0, visualHide = 0, covered = null;
const analysers = new WeakMap();

// Only the wired element can be connected; everything it plays then goes through here.
function analyser() {
  if (audio !== wired || !context) return null;
  let node = analysers.get(wired);
  if (!node) {
    node = context.createAnalyser();
    // Some 20 Hz a bin as in the player, also with a device at 192 kHz.
    node.fftSize = 2 ** Math.round(Math.log2(context.sampleRate / 21.5));
    node.smoothingTimeConstant = 0;
    context.createMediaElementSource(wired).connect(node);
    node.connect(context.destination);
    analysers.set(wired, node);
  }
  return node;
}

let spectrum = null;

function levels() {
  const result = new Float32Array(bands);
  const node = analyser();
  if (!node || audio.paused || audio.muted || !audio.volume) return result;
  spectrum ??= new Float32Array(node.frequencyBinCount);
  node.getFloatFrequencyData(spectrum);
  // The element's volume reaches the analyser: taken out, as the player's levels do not follow it either.
  const quiet = 20 * Math.log10(audio.volume);
  const bin = band => Math.round(40 * (16000 / 40) ** (band / bands) * node.fftSize / context.sampleRate);
  for (let band = 0; band < bands; band++) {
    let most = -Infinity;
    for (let k = bin(band); k < Math.max(bin(band) + 1, bin(band + 1)) && k < spectrum.length; k++) {
      most = Math.max(most, spectrum[k]);
    }
    // The analyser's window takes 13.6 dB of a sine at full scale, which here is 0 dB as in the player.
    result[band] = Math.min(1, Math.max(0, 1 + (most + 13.6 - quiet) / 60));
  }
  return result;
}

function step(seconds) {
  const now = levels();
  sinceRow += seconds;
  if (sinceRow >= .08) {
    sinceRow = 0;
    for (let row = rows - 1; row > 0; row--) rowsBefore[row].set(row === 1 ? bars : rowsBefore[row - 1]);
  }
  for (let band = 0; band < bands; band++) {
    bars[band] = Math.max(now[band], bars[band] - 1.6 * seconds);
    if (bars[band] >= peaks[band]) {
      peaks[band] = bars[band];
      held[band] = .5;
    } else if ((held[band] -= seconds) <= 0) peaks[band] = Math.max(bars[band], peaks[band] - .5 * seconds);
  }
  // To and fro while there is sound; not for who wants less movement.
  if (now.some(level => level > 0) && !matchMedia('(prefers-reduced-motion: reduce)').matches) turned += seconds;
}

// Hue from blue in the deep to red in the high ones, saturation .85, as in the player.
function colour(band, light) {
  const hue = (220 - 220 * band / (bands - 1)) / 60;
  const channel = n => Math.round(255 * light * (1 - .85 * Math.max(0, Math.min(1, Math.min((n + hue) % 6, 4 - (n + hue) % 6)))));
  return `rgb(${channel(5)} ${channel(3)} ${channel(1)})`;
}

function draw() {
  const scaled = Math.min(1.5, devicePixelRatio);
  const width = Math.round(canvas.clientWidth * scaled), height = Math.round(canvas.clientHeight * scaled);
  if (canvas.width !== width || canvas.height !== height) Object.assign(canvas, { width, height });
  const pen = canvas.getContext('2d');
  pen.clearRect(0, 0, width, height);
  if (audio !== wired) return;
  if (visualKind === 'bars') {
    const each = width * .9 / bands, tall = height * .8, floor = height * .9;
    for (let band = 0; band < bands; band++) {
      // The gap of a bar is split to both sides, so that the row stands in the middle.
      const x = width * .05 + (band + .1) * each;
      pen.fillStyle = colour(band, 1);
      pen.fillRect(x, floor - bars[band] * tall, each * .8, bars[band] * tall);
      pen.fillStyle = '#fff';
      pen.fillRect(x, floor - peaks[band] * tall - 3, each * .8, 3);
    }
    return;
  }
  const turn = .6 * Math.sin(turned / 8), sin = Math.sin(turn), cos = Math.cos(turn);
  const down = Math.sin(.5), level = Math.cos(.5), distance = 30;
  const scale = Math.min(width / 30, height / 19.8) * distance;
  // Fewer and wider bars on the same floor where the computer cannot keep up.
  const columns = slow ? 10 : bands, depth = slow ? 10 : rows, gap = bands / columns, half = .38 * gap;
  const heights = (row, column) => {
    let most = 0;
    for (let band = Math.floor(column * gap); band < Math.floor((column + 1) * gap); band++) {
      most = Math.max(most, row ? rowsBefore[row][band] : bars[band]);
    }
    return most;
  };
  const across = column => (column - (columns - 1) / 2) * gap;
  const project = (x, y, z) => {
    const across = x * cos - z * sin, into = x * sin + z * cos;
    const far = distance + into * level - y * down;
    return [across / far, (y * level + into * down) / far];
  };
  // By perspective the turned field is not even around its middle: its outline is put in the middle instead. Bars as
  // high as most are (4), on a floor of half width 7.9.
  const corners = [-7.9, 7.9].flatMap(x => [0, 4].flatMap(y => [-7.9, 7.9].map(z => project(x, y, z))));
  const middle = side => (Math.min(...corners.map(c => c[side])) + Math.max(...corners.map(c => c[side]))) / 2;
  const centreX = width / 2 - middle(0) * scale, centreY = height / 2 + middle(1) * scale;
  const place = (x, y, z) => {
    const [across, up] = project(x, y, z);
    return [centreX + across * scale, centreY - up * scale];
  };
  const face = (fill, ...points) => {
    pen.fillStyle = fill;
    pen.beginPath();
    for (const point of points) pen.lineTo(...point);
    pen.fill();
  };
  // Where the camera stands, in the field's own terms.
  const eye = -distance * level * sin;
  const order = [...Array(columns).keys()].sort((a, b) => Math.abs(across(b) - eye) - Math.abs(across(a) - eye));
  // The rows from back to front, in each the ones further from the camera's side first.
  for (let row = depth - 1; row >= 0; row--) for (const column of order) {
    const x = across(column), z = (row - (depth - 1) / 2) * gap, h = .06 + heights(row, column) * 7;
    const front = z - half, band = column * (bands - 1) / (columns - 1);
    const light = 1 - .6 * row / depth;
    face(colour(band, .72 * light), place(x - half, 0, front), place(x + half, 0, front), place(x + half, h, front),
      place(x - half, h, front));
    // By perspective the side that shows depends on where the bar stands, not only on the turn.
    const side = eye < x - half ? x - half : eye > x + half ? x + half : null;
    if (side !== null) {
      face(colour(band, .5 * light), place(side, 0, z - half), place(side, 0, z + half), place(side, h, z + half),
        place(side, h, z - half));
    }
    face(colour(band, light), place(x - half, h, z - half), place(x + half, h, z - half), place(x + half, h, z + half),
      place(x - half, h, z + half));
  }
}

// What plays, below the picture.
function tellVisual() {
  const item = heardItem;
  if (!item) return;
  const title = nowTitle(item);
  if ($('visual-title').textContent !== title) $('visual-title').textContent = title;
  if (covered !== item) {
    covered = item;
    const art = preview(item);
    art.ondblclick = null;
    $('visual-cover').replaceChildren(art);
  }
  $('visual-none').hidden = audio === wired || !isStream(item);
}

// Pictures that keep coming under 18 a second: a smaller field from then on.
let paced = 0, pictures = 0, slow = false;
function measurePace(milliseconds) {
  // A long gap is a tab that was away, not a slow computer.
  if (slow || milliseconds > 500) return;
  paced += milliseconds;
  pictures++;
  if (paced < 3000) return;
  slow = paced / pictures > 55;
  paced = pictures = 0;
}

function frame(now) {
  if (!visual.open) return;
  drawing = requestAnimationFrame(frame);
  // At most 30 a second, moved by the time that has passed; what there is no time for is left out.
  if (now - drawn < 32) return;
  measurePace(now - drawn);
  const seconds = Math.min(.2, (now - drawn) / 1000);
  drawn = now;
  step(seconds);
  draw();
  tellVisual();
}

function showVisual() {
  // Not for what began while it was off: that plays on the plain element until the next title.
  $('dock-visual').hidden = !canVisualize || visualKind === 'off' || (audio !== wired && !unanalysable.has(heardItem?.url));
  if (visualKind === 'off') visual.close();
}

function wakeVisual() {
  visualStage.classList.add('awake');
  clearTimeout(visualHide);
  visualHide = setTimeout(() => visualStage.querySelector('.buttons :focus-visible, .controls :focus-visible') ? wakeVisual()
    : visualStage.classList.remove('awake'), hideSeconds * 1000);
}

// The music bar's own controls are in the view while it is open.
function placeControls() {
  const controls = dock.querySelector('.controls') ?? $('visual-controls').querySelector('.controls');
  if (!controls) return;
  if (visual.open) $('visual-controls').append(controls);
  else audio.after(controls);
}

function openVisual() {
  // Only from a click does a browser let sound run through Web Audio. Large buffers: the sound comes first.
  context ??= new AudioContext({ latencyHint: 'playback' });
  context.resume();
  if (visual.open) return;
  visual.showModal();
  dock.hidden = true;
  placeControls();
  wakeVisual();
  drawn = performance.now();
  drawing = requestAnimationFrame(frame);
  tellVisual();
}

// A press on a piece of music shows the view at once, where this browser can.
function showMusic() {
  if (audio === wired) openVisual();
}

$('dock-visual').onclick = openVisual;
$('visual-close').onclick = () => visual.close();
visual.onclose = () => {
  // It tells a moment late: it may be open again.
  if (visual.open) return;
  cancelAnimationFrame(drawing);
  placeControls();
  // The bar only for what still plays.
  dock.hidden = !heardItem;
  if (document.fullscreenElement) document.exitFullscreen();
};
const visualFull = () => { if (document.fullscreenElement) document.exitFullscreen(); else visualStage.requestFullscreen?.(); };
visual.querySelector('.full').onclick = visualFull;
visual.querySelector('.full').hidden = !document.fullscreenEnabled;
canvas.ondblclick = visualFull;
for (const action of ['pointermove', 'click', 'keydown']) visualStage.addEventListener(action, wakeVisual);
document.addEventListener('fullscreenchange', wakeVisual);

// What is listed of the same kind as the chosen one, to go on in and to skip through.
let listed = [], queue = null;
let repeat = 'off';
try { repeat = localStorage.getItem('repeat') || 'off'; } catch { /* storage may be blocked */ }
const repeats = { off: 'one', one: 'all', all: 'off' };
const repeatLabels = { off: 'Repeat: off', one: 'Repeat: one', all: 'Repeat: all' };

function enqueue(item) {
  const list = listed.filter(other => !other.folder && kindOf(other) === kindOf(item));
  queue = { list, index: list.indexOf(item) };
}

// Where a step would lead; -1 past an end.
function target(step) {
  if (!queue || queue.list.length < 2) return -1;
  const count = queue.list.length, index = queue.index + step;
  if (repeat === 'all') return (index + count) % count;
  return index >= 0 && index < count ? index : -1;
}

function skip(step) {
  const index = target(step);
  if (index < 0) return;
  queue.index = index;
  open(queue.list[index]);
}

// A broadcast that ends has broken off: it does not lead to the next one.
function ended(item) {
  if (isStream(item) || kindOf(item) === 'image') return;
  if (repeat === 'one' || (repeat === 'all' && queue?.list.length === 1)) open(item);
  else skip(1);
}

// Pictures one after the other, each for the chosen time from the moment it is there.
let sliding = false, slide = 0, slideSeconds = 5, coming = null;
try { slideSeconds = Number(localStorage.getItem('slideSeconds')) || 5; } catch { /* storage may be blocked */ }
const slideChoices = [3, 5, 10, 15, 30, 60];
if (!slideChoices.includes(slideSeconds)) slideSeconds = 5;
$('hide-seconds').append(...hideChoices.map(seconds => element('option', { value: seconds, textContent: seconds })));
$('hide-seconds').value = hideSeconds;
$('hide-seconds').onchange = () => {
  hideSeconds = Number($('hide-seconds').value);
  try { localStorage.setItem('hideSeconds', hideSeconds); } catch { /* as above */ }
};
$('visualizer').value = visualKind;
$('visualizer').onchange = () => {
  visualKind = $('visualizer').value;
  try { localStorage.setItem('visualizer', visualKind); } catch { /* as above */ }
  showVisual();
};
$('slide-seconds').append(...slideChoices.map(seconds => element('option', { value: seconds, textContent: seconds })));
$('slide-seconds').value = slideSeconds;
$('slide-seconds').onchange = () => {
  slideSeconds = Number($('slide-seconds').value);
  try { localStorage.setItem('slideSeconds', slideSeconds); } catch { /* as above */ }
};

function waitSlide() {
  clearTimeout(slide);
  if (!sliding) return;
  slide = setTimeout(() => {
    // The dialog tells of its closing a moment late.
    if (!viewer.open) return;
    if (target(1) >= 0) return skip(1);
    sliding = false;
    showQueue();
  }, slideSeconds * 1000);
}

$('slides').onclick = () => {
  sliding = !sliding;
  // Started on the last one, it begins again at the first.
  if (sliding && target(1) < 0) { queue.index = 0; return open(queue.list[0]); }
  showQueue();
  waitSlide();
};

// From the list, without opening a picture first.
const listedPictures = () => listed.filter(item => !item.folder && kindOf(item) === 'image');
$('slides-start').onclick = () => {
  const [first] = listedPictures();
  enqueue(first);
  sliding = true;
  open(first);
};

function showQueue() {
  const pictures = !!queue?.list.length && kindOf(queue.list[0]) === 'image';
  // A picture is not repeated by itself: for a slideshow "one" is the same as "off".
  const mode = pictures && repeat === 'one' ? 'off' : repeat;
  $('slides').hidden = !pictures || queue.list.length < 2;
  $('slides').ariaPressed = String(sliding);
  viewer.querySelector('[data-repeat]').hidden = pictures && !sliding;
  for (const button of document.querySelectorAll('[data-skip]')) button.disabled = target(Number(button.dataset.skip)) < 0;
  for (const button of document.querySelectorAll('[data-repeat]')) button.textContent = tr(repeatLabels[mode] ?? repeatLabels.off);
}

for (const button of document.querySelectorAll('[data-skip]')) button.onclick = () => skip(Number(button.dataset.skip));
for (const button of document.querySelectorAll('[data-repeat]')) {
  button.onclick = () => {
    repeat = sliding ? (repeat === 'all' ? 'off' : 'all') : repeats[repeat] || 'off';
    try { localStorage.setItem('repeat', repeat); } catch { /* as above */ }
    showQueue();
  };
}

function open(item) {
  crowded = false;
  const kind = kindOf(item);
  if (kind !== 'image') sliding = false;
  showQueue();
  // In a slideshow the picture stays until the next one is there.
  const held = sliding && !!stage.querySelector('img');
  if (held) clearTimeout(slide); else clearStage();
  if (kind === 'audio') return listen(item);
  if (framing) framing();
  audio.pause();
  $('viewer-title').textContent = item.title;
  Object.assign($('viewer-download'), { href: link(item.url), download: fileName(item), hidden: isStream(item) });
  if (!viewer.open) viewer.showModal();
  if (kind === 'image') {
    const image = element('img', { alt: item.title, className: sliding ? 'appear' : '' });
    coming = image;
    // Not for one that was given up meanwhile.
    image.onload = () => {
      if (coming !== image) return;
      if (held) stage.replaceChildren(image);
      waitSlide();
    };
    image.onerror = () => { if (coming === image) { failed(stage, item); waitSlide(); } };
    image.src = link(item.url);
    if (!held) stage.replaceChildren(image);
  } else {
    // A film ends the music: its bar goes too.
    $('dock-close').click();
    watch(item);
  }
}

// Lets go of what the viewer played before.
function clearStage() {
  clearTimeout(slide);
  coming = null;
  const video = stage.querySelector('video');
  if (video) {
    stopConverted(video);
    video.onerror = video.onloadedmetadata = video.onended = null;
    video.removeAttribute('src');
    video.load();
  }
  stage.replaceChildren();
}

// hls.js plays TV where the browser cannot by itself. Loaded on the first use only.
let hlsScript;
function loadHls() {
  return hlsScript ??= new Promise((resolve, reject) => {
    const script = element('script', { src: 'hls.min.js' });
    script.onload = resolve;
    script.onerror = () => { hlsScript = null; script.remove(); reject(); };
    document.head.append(script);
  });
}

async function playChannel(video, item) {
  await loadHls().catch(() => {});
  if (!viewer.open || video.parentElement !== stage) return;
  if (!window.Hls?.isSupported()) {
    return failed(stage, item, tr('This browser cannot play TV streams. Open this page in one that can.'));
  }
  const hls = new Hls();
  let recovered = false;
  hls.on(Hls.Events.ERROR, (_, data) => {
    if (!data.fatal) return;
    // A broken piece of the picture can be got over once; hls.js has retried the network by itself before.
    if (data.type === Hls.ErrorTypes.MEDIA_ERROR && !recovered) { recovered = true; return hls.recoverMediaError(); }
    failed(stage, item, tr('{0} cannot be played.', item.title));
  });
  const tracks = $('viewer-tracks');
  // Only with a choice. The names are the station's own.
  hls.on(Hls.Events.AUDIO_TRACKS_UPDATED, () => {
    tracks.replaceChildren(...hls.audioTracks.map((track, i) => element('option', { value: i,
      textContent: track.name || track.lang || tr('Audio {0}', i + 1) })));
    tracks.value = hls.audioTrack;
    tracks.hidden = hls.audioTracks.length < 2;
  });
  hls.on(Hls.Events.AUDIO_TRACK_SWITCHED, () => { tracks.value = hls.audioTrack; });
  tracks.onchange = () => { hls.audioTrack = Number(tracks.value); };
  endings.set(video, () => { tracks.hidden = true; tracks.onchange = null; tracks.replaceChildren(); hls.destroy(); });
  hls.loadSource(link(item.url));
  hls.attachMedia(video);
  // hls.js tells of its own failures.
  video.addEventListener('loadedmetadata', () => {
    // Subtitles need the page's own controls, as for a film.
    if (!endings.has(video) || !(ownControls() || (hls.subtitleTracks.length && document.fullscreenEnabled))) return;
    video.controls = false;
    // Off until chosen, as for a film, and never drawn by the browser.
    hls.subtitleDisplay = false;
    hls.subtitleTrack = -1;
    stage.append(converted(video, item, null, stage, () => {}, true, hls));
  }, { once: true });
}

// One volume for the sound and every video.
let loudness = 1;

function heard(media) {
  loudness = audio.volume = media.volume;
  for (const slider of document.querySelectorAll('.volume input')) slider.value = loudness;
}

const plain = audio;
// For the visualizer. Once connected to Web Audio an element stays so, and plays a station that does not allow that
// silently: such a station, and everything while the visualizer is off, is played by the plain one.
const wired = element('audio', { crossOrigin: 'anonymous', controls: true, hidden: true });
plain.after(wired);
plain.onvolumechange = wired.onvolumechange = event => heard(event.target);

function use(next) {
  if (next === audio) return;
  stopConverted(audio);
  audio.pause();
  audio.onerror = audio.onended = audio.onloadedmetadata = null;
  audio.removeAttribute('src');
  audio.load();
  audio.hidden = true;
  audio = next;
  audio.hidden = false;
  audio.volume = loudness;
}

// An iPhone takes no volume from a page, only from its buttons: no slider that does nothing. Asked a moment later,
// as some versions take it at first.
const probe = new Audio();
probe.volume = .5;
let fixedVolume = probe.volume !== .5;
setTimeout(() => document.body.classList.toggle('fixed-volume', fixedVolume = probe.volume !== .5), 100);

// Phones and touch screens get the page's controls for every file: the browser's have no volume there, and nothing
// can be put into them. An iPhone keeps them, it needs them for full screen.
const ownControls = () => !fixedVolume && matchMedia('(max-width: 40rem), (pointer: coarse)').matches;

// Plays the file as it is, unless the browser cannot: then converted, if the server can.
async function watch(item) {
  const video = element('video', { controls: true, autoplay: true, playsInline: true });
  video.volume = loudness;
  video.onvolumechange = () => heard(video);
  stage.replaceChildren(video);
  if (isHls(item) && !video.canPlayType('application/vnd.apple.mpegurl')) return playChannel(video, item);
  video.onended = () => ended(item);
  const about = await info(item);
  if (!viewer.open || video.parentElement !== stage) return;
  const convert = () => {
    // A converted file without a picture would ask to be converted again.
    video.onloadedmetadata = null;
    video.controls = false;
    stage.append(converted(video, item, about, stage, text => failed(stage, item, text)));
  };
  if (about?.convert) return convert();
  video.onerror = () => about ? convert() : failed(stage, item);
  // Some formats give sound and no picture without complaining.
  video.onloadedmetadata = () => {
    if (!video.videoWidth && about) { video.onerror = null; convert(); }
    // Subtitles and the chapter bar need the page's own controls; without full screen for them (iPhone) the
    // browser's stay.
    else if (ownControls() || (document.fullscreenEnabled
      && ((about?.subtitles?.length && about.seconds) || ($('strip').checked && marks(about).length)))) {
      video.onloadedmetadata = null;
      video.controls = false;
      // What fails while playing is still converted.
      stage.append(converted(video, item, about, stage, () => {
        stopConverted(video);
        if (about) convert(); else failed(stage, item);
      }, true));
    }
  };
  video.src = link(item.url);
}

let listening = 0, sounding = null, heardItem = null;

// What a station says it plays (ICY). The browser asks it itself: the server fetches no address of a playlist.
let song = '';
const nowTitle = item => (item.artist ? tr('{0} by {1}', item.title, item.artist) : item.title) + (song ? ' · ' + song : '');

// The song of the first block; null for a station that names none at all, undefined when this block is empty.
async function readSong(response) {
  const every = Number(response.headers.get('icy-metaint'));
  if (!(every > 0 && every <= 1e6) || !response.body) return null;
  const reader = response.body.getReader();
  const bytes = new Uint8Array(every + 1 + 255 * 16);
  let got = 0;
  while (got <= every || got < every + 1 + bytes[every] * 16) {
    const { done, value } = await reader.read();
    if (done) return null;
    bytes.set(value.subarray(0, bytes.length - got), got);
    got = Math.min(bytes.length, got + value.length);
  }
  const block = bytes.subarray(every + 1, every + 1 + bytes[every] * 16);
  let text;
  try { text = new TextDecoder('utf-8', { fatal: true }).decode(block); } catch { text = new TextDecoder('latin1').decode(block); }
  // A song may hold an apostrophe: only one before a semicolon ends it.
  const from = text.indexOf("StreamTitle='"), to = text.indexOf("';", from + 13);
  return from < 0 || to < 0 ? undefined : text.slice(from + 13, to).replace(/[\p{Cc}\p{Cf}]/gu, '').trim();
}

async function followSongs(item, request) {
  const ask = async (url, headers, use) => {
    const stop = new AbortController();
    const limit = setTimeout(() => stop.abort(), 10000);
    try {
      return await use(await fetch(url, { headers, signal: stop.signal, cache: 'no-store', credentials: 'omit' }));
    } finally {
      clearTimeout(limit);
      // A station never ends by itself.
      stop.abort();
    }
  };
  try {
    // First where it leads: a browser follows no redirect when it asks whether it may send a header.
    const url = await ask(link(item.url), {}, response => response.url);
    const show = text => {
      song = text;
      $('dock-title').textContent = nowTitle(item);
      tellVisual();
    };
    for (let failed = 0; request === listening && heardItem === item;) {
      let wait = 2000;
      if (!audio.paused && !document.hidden) {
        // Each time some of the stream is loaded a second time: not too often.
        wait = 30000;
        try {
          const found = await ask(url, { 'Icy-MetaData': '1' }, readSong);
          if (found === null || request !== listening || heardItem !== item) return;
          if (found !== undefined) show(found);
          failed = 0;
        } catch {
          // A gap of the network passes. After three in a row: no more asking, and no old song for good.
          if (++failed === 3) {
            if (request === listening && heardItem === item) show('');
            return;
          }
        }
      }
      await new Promise(done => setTimeout(done, wait));
    }
  } catch { /* a station that does not let pages read it says nothing */ }
}
// Stations which gave nothing to an element that asked for the right to analyse them.
const unanalysable = new Set();

async function listen(item) {
  const request = ++listening;
  sounding = item.id;
  heardItem = item;
  use(canVisualize && visualKind !== 'off' && !unanalysable.has(item.url) ? wired : plain);
  showVisual();
  stopConverted(audio);
  audio.pause();
  audio.controls = true;
  // What cannot be analysed has the bar only.
  if (audio !== wired) visual.close();
  dock.hidden = visual.open;
  song = '';
  $('dock-title').textContent = nowTitle(item);
  if (isStream(item) && !isHls(item)) followSongs(item, request);
  const about = await info(item);
  if (request !== listening) return;
  const fail = text => {
    visual.close();
    dock.hidden = false;
    stopConverted(audio);
    $('dock-title').textContent = crowded ? crowdedText()
      : text || tr('This browser cannot play {0}. Download it instead.', item.title);
  };
  const own = direct => {
    audio.controls = false;
    audio.after(converted(audio, item, about, null, direct ? unplayable : fail, direct));
    placeControls();
  };
  const convert = () => own(false);
  if (about?.convert) return convert();
  const unplayable = () => {
    // A station that does not allow the analysis fails as a whole: once more without it.
    if (audio === wired && isStream(item)) {
      unanalysable.add(item.url);
      return listen(item);
    }
    if (about) { stopConverted(audio); convert(); }
    else fail(isStream(item) ? tr('{0} cannot be played.', item.title) : '');
  };
  audio.onerror = unplayable;
  audio.onended = () => ended(item);
  audio.onloadedmetadata = () => {
    audio.onloadedmetadata = null;
    // Not before: what never loads keeps the browser's controls. The visualizer's view needs the page's.
    if (audio === wired || ownControls()) own(true);
  };
  audio.src = link(item.url);
  audio.play().catch(() => {});
}

$('viewer-close').onclick = () => viewer.close();
viewer.onclose = () => {
  if (document.fullscreenElement) document.exitFullscreen();
  sliding = false;
  clearStage();
  nextFrame();
};
$('dock-close').onclick = () => {
  listening++;
  heardItem = null;
  visual.close();
  stopConverted(audio);
  audio.onerror = audio.onended = audio.onloadedmetadata = null;
  audio.removeAttribute('src');
  audio.load();
  dock.hidden = true;
};

// Which folder is shown; an answer for another one is dropped.
let folder = '', shown = 0, wanted = 0, listing = '';
// The way to the folder shown, root first.
let trail = [];

function address(start) {
  return (folder.startsWith('search=') ? 'api/search?q=' + encodeURIComponent(folder.slice(7))
    : 'api/browse?id=' + encodeURIComponent(folder)) + '&start=' + start;
}

async function load() {
  const request = ++wanted;
  more.hidden = true;
  if (shown === 0) { trail = []; offer(); }
  status.textContent = tr('Loading…');
  const searched = folder.startsWith('search=') ? folder.slice(7) : null;
  try {
    const response = await fetch(address(shown));
    if (request !== wanted) return;
    if (!response.ok) {
      status.textContent = response.headers.get('X-Busy')
        ? crowdedText() : response.status === 404
        ? tr('This folder is not there any more.') : tr('The server could not list this folder.');
      if (response.status === 404) $('path').replaceChildren(element('li', {},
        element('a', { href: '#0', textContent: tr('Back to the start') })));
      return;
    }
    const page = await response.json();
    if (request !== wanted) return;
    if (shown === 0) {
      listing = JSON.stringify(page);
      trail = searched === null ? page.path : [];
      offer();
      const crumbs = searched === null ? page.path : [{ id: '0' }, { title: tr('Search results') }];
      $('path').replaceChildren(...crumbs.map((part, i) => element('li', {}, i === crumbs.length - 1
        ? element('h1', { textContent: i === 0 ? tr('Media library') : titled(part) })
        : element('a', { href: '#' + encodeURIComponent(part.id), textContent: i === 0 ? tr('Media library') : titled(part) }))));
      items.replaceChildren();
      listed = [];
      // One folder up, but never out of a shared folder: the path of one is root, "folders", itself.
      const depth = searched === null ? page.path.length : 0;
      if (depth > 3 || (depth === 3 && page.path[1].id !== 'folders'))
        items.append(card({ folder: true, up: true, id: page.path[depth - 2].id, title: '..' }));
    }
    listed.push(...page.items);
    items.append(...page.items.map(card));
    shown += page.items.length;
    $('slides-start').hidden = listedPictures().length < 2;
    more.hidden = page.items.length === 0 || shown >= page.total;
    status.textContent = page.total > 0 ? ''
      : searched === null ? tr('Nothing here yet. The server may still be reading its folders.') : tr('No title contains this.');
  } catch {
    if (request === wanted) status.textContent = tr('The server does not answer. Reload the page to try again.');
  }
}

// The folder to return to when the search is emptied.
let before = '#0', typing = 0;
$('search').oninput = () => {
  clearTimeout(typing);
  // Not at every letter.
  typing = setTimeout(() => {
    const text = $('search').value.trim();
    const searching = folder.startsWith('search=');
    if (!text) { if (searching) location.hash = before; return; }
    const hash = '#' + encodeURIComponent('search=' + text);
    // One entry in the history for a search, however long it is typed.
    if (searching) location.replace(hash);
    else { before = location.hash || '#0'; location.hash = hash; }
  }, 300);
};

// Where each folder was left, to come back to the same place.
const places = new Map();
history.scrollRestoration = 'manual';

async function show() {
  const next = decodeURIComponent(location.hash.slice(1)) || '0';
  if (folder) places.set(folder, { y: scrollY, shown });
  // Only on the way up, by "..", the path or the browser's Back: what is entered begins at the top.
  const back = trail.some(part => part.id === next) ? places.get(next) : null;
  const child = back && trail[trail.findIndex(part => part.id === next) + 1]?.id;
  folder = next;
  const searched = folder.startsWith('search=') ? folder.slice(7) : '';
  if ($('search').value.trim() !== searched) $('search').value = searched;
  shown = 0;
  visible.disconnect();
  if (framing) framing();
  frames = [];
  items.replaceChildren();
  $('slides-start').hidden = true;
  if (viewer.open) viewer.close();
  scrollTo(0, 0);
  await load();
  if (!back) return;
  // As many pages as were there before.
  while (folder === next && shown < back.shown && !more.hidden) await load();
  if (folder !== next) return;
  scrollTo(0, back.y);
  const at = listed.findIndex(item => item.id === child);
  if (at >= 0) items.children[items.children.length - listed.length + at]
    .querySelector('a, button')?.focus({ preventScroll: true });
}

// How far the server is with reading its folders; what it has read by then is listed.
let listedUpdate = null;

function scanning(state) {
  $('scan').hidden = !state.scanning;
  if (!state.scanning) return;
  const bar = $('scan-bar');
  if (state.listing) {
    bar.removeAttribute('value');
    $('scan-text').textContent = tr('Looking through the folders: {0} files found', state.files.toLocaleString(language));
    return;
  }
  const known = state.total > 0;
  if (known) { bar.max = state.total; bar.value = state.files; } else bar.removeAttribute('value');
  const files = state.files.toLocaleString(language);
  $('scan-text').textContent = known ? tr('Reading the files: {0} of {1} files ({2} %)', files,
    state.total.toLocaleString(language), Math.floor(100 * state.files / state.total))
    : tr('Reading the files: {0} files', files);
}

async function watchScan() {
  let soon = false;
  try {
    const response = document.hidden ? null : await fetch('api/status');
    if (response?.ok) {
      const state = await response.json();
      scanning(state);
      soon = state.scanning;
      // Not while something is open or further pages are shown: neither must be lost.
      if (listedUpdate === null) listedUpdate = state.update;
      else if (listedUpdate !== state.update && !viewer.open && shown <= 100) {
        listedUpdate = state.update;
        // Rebuilding the same list would only make the previews start over.
        const page = await (await fetch(address(0))).json();
        if (JSON.stringify(page) !== listing) {
          visible.disconnect();
          frames = [];
          shown = 0;
          load();
        }
      }
    }
  } catch { /* load() says so when the server is gone */ }
  setTimeout(watchScan, soon ? 3000 : 15000);
}

// Upload and delete, where the server has them switched on. The token is sent by this script only.
let writing = false, token = null, uploading = false;
try { token = sessionStorage.getItem('token'); } catch { /* storage may be blocked */ }

function keep(value) {
  token = value;
  try { value ? sessionStorage.setItem('token', value) : sessionStorage.removeItem('token'); } catch { /* as above */ }
  offer();
}

// Files go into folders of the disk, below "folders", and into nothing else.
const uploadFolder = () => writing && trail.length >= 3 && trail[1].id === 'folders'
  && trail[trail.length - 1].storage ? trail[trail.length - 1].id : null;

function offer() {
  $('login').hidden = !writing;
  $('login').textContent = tr(token ? 'Log out' : 'Log in');
  $('manage').hidden = !deletable();
  for (const button of document.querySelectorAll('.delete')) button.hidden = !deletable();
}

const deletable = () => token && uploadFolder();

// Offered for a file or a playlist of a folder.
function deleteButton(item) {
  const button = element('button', { type: 'button', className: 'delete', textContent: tr('Delete'),
    ariaLabel: tr('Delete {0}', item.title), hidden: !deletable() });
  button.onclick = async () => {
    if (!confirm(tr('Delete "{0}" for good? There is no recycle bin.', item.title))) return;
    const response = await fetch('api/file?id=' + encodeURIComponent(item.id),
      { method: 'DELETE', headers: { 'X-Token': token } }).catch(() => null);
    if (response?.ok) return show();
    $('manage-status').textContent = refused(response?.status, item.title);
  };
  return button;
}

function refused(code, name) {
  // What says so beside the folder is hidden without a login.
  if (code === 401) { keep(null); signIn(); $('signin-status').textContent = tr('please log in again'); }
  const why = { 400: 'the name is not allowed or the file is not complete', 401: 'please log in again',
    403: 'the server may not write there', 404: 'it is not there any more', 409: 'there is a file of that name',
    415: 'only media files and playlists are taken', 503: 'too many uploads at once', 507: 'not enough space' };
  return name + ': ' + tr(why[code] || 'the server does not answer');
}

// XMLHttpRequest: fetch tells nothing about how much has been sent.
function send(folder, file) {
  return new Promise(done => {
    const request = new XMLHttpRequest();
    request.open('PUT', 'api/file?folder=' + encodeURIComponent(folder) + '&name=' + encodeURIComponent(file.name));
    request.setRequestHeader('X-Token', token);
    request.upload.onprogress = e => {
      if (e.lengthComputable) { $('upload-bar').max = e.total; $('upload-bar').value = e.loaded; }
    };
    request.onload = () => done(request.status);
    request.onerror = request.onabort = () => done(0);
    request.send(file);
  });
}

async function upload(files) {
  const into = uploadFolder();
  if (!into || !token || uploading || !files.length) return;
  uploading = true;
  $('upload-bar').hidden = false;
  let added = 0;
  // Shown at the end: the line of the next file would cover them.
  const problems = [];
  for (const [index, file] of [...files].entries()) {
    $('manage-status').textContent = tr('Uploading {0} of {1}: {2}', index + 1, files.length, file.name);
    const code = await send(into, file);
    if (code === 201) { added++; continue; }
    problems.push(refused(code, file.name));
    if (code === 401 || code === 0) break;
  }
  uploading = false;
  $('upload-bar').hidden = true;
  const done = added === 1 ? tr('Uploaded.') : added > 1 ? tr('{0} files uploaded.', added) : '';
  $('manage-status').textContent = [done, ...problems].filter(Boolean).join(' · ');
  if (added && uploadFolder() === into) show();
}

// Leaving the page would cut the upload off.
addEventListener('beforeunload', e => { if (uploading) e.preventDefault(); });

$('upload').onclick = () => $('upload-files').click();
$('upload-files').onchange = async () => { await upload($('upload-files').files); $('upload-files').value = ''; };
// A file dropped beside a folder must not replace the page.
addEventListener('dragover', e => { if (e.dataTransfer.types.includes('Files')) e.preventDefault(); });
addEventListener('drop', e => {
  if (!e.dataTransfer.types.includes('Files')) return;
  e.preventDefault();
  upload(e.dataTransfer.files);
});

function signIn() {
  $('signin-status').textContent = '';
  $('signin').showModal();
}
$('login').onclick = () => token ? keep(null) : signIn();
$('signin-close').onclick = () => $('signin').close();
$('signin-form').onsubmit = async e => {
  e.preventDefault();
  $('signin-status').textContent = tr('Checking…');
  const response = await fetch('api/login', { method: 'PUT',
    body: JSON.stringify({ user: $('user').value, password: $('password').value }) }).catch(() => null);
  if (response?.ok) {
    keep((await response.json()).token);
    $('password').value = '';
    $('signin').close();
    return;
  }
  $('signin-status').textContent = response?.status === 429 ? tr('Too many attempts. Try again in a few minutes.')
    : response?.status === 401 ? tr('Wrong user or password.') : tr('The server does not answer.');
};

fetch('api/write').then(response => { writing = response.ok; offer(); }).catch(() => { /* reading works */ });

try { $('strip').checked = localStorage.getItem('strip') === 'on'; } catch { /* storage may be blocked */ }
// From the next film on.
$('strip').onchange = () => {
  try { localStorage.setItem('strip', $('strip').checked ? 'on' : 'off'); } catch { /* as above */ }
};

try { previews.checked = localStorage.getItem('previews') !== 'off'; } catch { /* storage may be blocked */ }
previews.onchange = () => {
  try { localStorage.setItem('previews', previews.checked ? 'on' : 'off'); } catch { /* as above */ }
  show();
};
more.onclick = load;

// A try to scroll on past the button is a press of it. It is hidden while a page is loading: no second request.
const past = () => !more.hidden && !document.querySelector('dialog[open]')
  && more.getBoundingClientRect().bottom <= innerHeight - $('dock').offsetHeight;
addEventListener('wheel', event => { if (event.deltaY > 0 && !event.ctrlKey && past()) load(); }, { passive: true });
// Of a swipe only one that began with the button already in sight.
let swiped = null;
addEventListener('touchstart', event => {
  swiped = event.touches.length === 1 && past() ? event.touches[0].clientY : null;
}, { passive: true });
addEventListener('touchend', event => {
  if (swiped !== null && swiped - event.changedTouches[0].clientY > 30 && past()) load();
  swiped = null;
}, { passive: true });
addEventListener('keydown', event => {
  if (['ArrowDown', 'PageDown', 'End', ' '].includes(event.key) && !event.shiftKey
    && !event.target.closest?.('input, select, button, audio') && past()) load();
});
// The tab says which version it shows.
fetch('about.json').then(response => response.json())
  .then(about => { document.title += ' - ' + about.name + ' ' + about.version; }).catch(() => {});
$('about-open').onclick = async () => {
  try {
    const about = await (await fetch('about.json')).json();
    $('about-title').textContent = about.name;
    $('about-version').textContent = tr('Version {0}', about.version);
    $('about-copyright').textContent = about.copyright;
  } catch { /* the name in the page stays */ }
  $('previews-status').textContent = '';
  $('about').showModal();
  usage();
};
// Asked anew for as long as the window is open.
let usageTimer;
async function usage() {
  clearTimeout(usageTimer);
  try {
    const used = await (await fetch('usage.json')).json();
    const size = bytes => bytes < 2 ** 20 ? Math.ceil(bytes / 2 ** 10).toLocaleString(language) + ' KB'
      : bytes < 2 ** 30 ? Math.round(bytes / 2 ** 20).toLocaleString(language) + ' MB'
      : (bytes / 2 ** 30).toLocaleString(language, { maximumFractionDigits: 1 }) + ' GB';
    const number = value => value.toLocaleString(language, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
    const kept = await fetch('api/previews').then(response => response.json()).catch(() => null);
    const pictures = kept && size(kept.bytes) + ' (' + kept.count.toLocaleString(language) + ')';
    $('previews-delete').hidden = !token || !kept?.count;
    $('previews-delete').dataset.size = pictures || '';
    // Each value on a line of its own below its name: a longer number moves nothing.
    $('about-usage').replaceChildren(...[
      [tr('Processor'), number(used.processor) + ' %'],
      [tr('Memory'), tr('{0} of {1}', size(used.memory), size(used.total))],
      [tr('Server data (JSON files)'), size(used.data)],
      ...(kept && (kept.save || kept.count) ? [[tr('Preview images'),
        kept.failed ? pictures + ' - ' + tr('cannot be saved') : pictures]] : []),
      ...used.drives.map(d => [tr('Drive {0}', d.name), tr('{0} free of {1}', size(d.free), size(d.total))]),
    ].flatMap(([name, value]) => [element('dt', { textContent: name }), element('dd', { textContent: value })]));
    $('about-usage').hidden = false;
  } catch { $('about-usage').hidden = true; }
  clearTimeout(usageTimer);
  if ($('about').open) usageTimer = setTimeout(usage, 2000);
}
$('about-close').onclick = () => $('about').close();
$('previews-delete').onclick = async () => {
  const button = $('previews-delete');
  if (!confirm(tr('Delete all preview pictures ({0})? They are made again when needed.', button.dataset.size))) return;
  button.disabled = true;
  const response = await fetch('api/previews', { method: 'DELETE', headers: { 'X-Token': token || '' } })
    .catch(() => null);
  button.disabled = false;
  if (response?.status === 401) keep(null);
  $('previews-status').textContent = tr(response?.ok ? 'Previews deleted'
    : response?.status === 401 ? 'please log in again' : 'Not all previews could be deleted');
  usage();
};

$('settings-open').onclick = async () => {
  const select = $('theme');
  if (!select.options.length) {
    let themes = [];
    try { themes = (await (await fetch('about.json')).json()).themes; } catch { /* the system's choice is left */ }
    select.replaceChildren(element('option', { value: 'system', textContent: tr('As the system') }),
      ...themes.map(t => element('option', { value: t.id, textContent: tr(t.name) })));
  }
  select.value = savedTheme();
  $('settings').showModal();
};
// At once: there is nothing to confirm.
$('theme').onchange = () => {
  showTheme($('theme').value);
  try { localStorage.setItem('theme', $('theme').value); } catch { /* storage may be blocked */ }
};
$('language').replaceChildren(...languages.map(([id, name]) => element('option', { value: id, textContent: name })));
$('language').value = language;
// Everything is drawn anew.
$('language').onchange = () => {
  try { localStorage.setItem('language', $('language').value); } catch { return; }
  location.reload();
};
// This browser's own choice, sent with each conversion: empty leaves it to the server.
try { $('conversion').value = localStorage.getItem('conversion') || ''; } catch { /* storage may be blocked */ }
// A value the list does not have leaves nothing selected.
if ($('conversion').selectedIndex < 0) $('conversion').value = '';
$('conversion').onchange = () => {
  try { localStorage.setItem('conversion', $('conversion').value); } catch { /* as above */ }
};
$('settings-close').onclick = () => $('settings').close();
addEventListener('hashchange', show);
show();
watchScan();
