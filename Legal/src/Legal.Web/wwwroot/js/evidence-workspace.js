import * as pdf from './pdf-passage-viewer.js';

export async function render(hostId, url, options) {
    const position = { left: window.scrollX, top: window.scrollY };
    const result = await pdf.render(hostId, url, options);
    window.scrollTo({ ...position, behavior: 'instant' });
    return result;
}
export function thumbnails(hostId) {
    return Array.from(document.getElementById(hostId)?.querySelectorAll('.ppv-page') || []).map(page => {
        const original = page.querySelector('canvas');
        if (!original) return null;
        const thumbnail = document.createElement('canvas');
        thumbnail.width = 90;
        thumbnail.height = Math.round(original.height * thumbnail.width / original.width);
        thumbnail.getContext('2d').drawImage(original, 0, 0, thumbnail.width, thumbnail.height);
        return { page: Number(page.dataset.page), image: thumbnail.toDataURL('image/png') };
    }).filter(Boolean);
}
export function jump(hostId, page) {
    const target = document.getElementById(hostId)?.querySelector(`[data-page="${Number(page)}"]`);
    if (target) target.scrollIntoView({ block: 'start', behavior: 'smooth' });
}
export function selection(textId) {
    const root = document.getElementById(textId);
    const selection = window.getSelection();
    if (!root || !selection?.rangeCount || selection.isCollapsed) return null;
    const range = selection.getRangeAt(0);
    if (!root.contains(range.commonAncestorContainer)) return null;
    const before = range.cloneRange();
    before.selectNodeContents(root);
    before.setEnd(range.startContainer, range.startOffset);
    const start = before.toString().length;
    const quote = range.toString();
    return quote.length ? { quote, start, end: start + quote.length } : null;
}
export function download(name, bytes, type) {
    const url = URL.createObjectURL(new Blob([new Uint8Array(bytes)], { type }));
    const anchor = document.createElement('a');
    anchor.href = url; anchor.download = name; anchor.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
export function savePosition(key, value) { sessionStorage.setItem(key, JSON.stringify(value)); }
export function loadPosition(key) {
    const value = sessionStorage.getItem(key);
    return value ? JSON.parse(value) : null;
}
export async function dispose(hostId) { await pdf.dispose(hostId); }
const intervalStops = new WeakMap();
export async function playInterval(playerId, startMs, endMs) {
    const player = document.getElementById(playerId);
    if (!player || !Number.isFinite(startMs) || !Number.isFinite(endMs) || startMs < 0 || endMs <= startMs) throw new Error('A valid recorded media interval is required.');
    if (player.readyState < 1) await new Promise((resolve, reject) => {
        player.addEventListener('loadedmetadata', resolve, { once: true });
        player.addEventListener('error', () => reject(new Error('Original media could not be loaded.')), { once: true });
    });
    if (endMs / 1000 > player.duration) throw new Error('Recorded interval exceeds the original media duration.');
    const previous = intervalStops.get(player);
    if (previous) player.removeEventListener('timeupdate', previous);
    const stop = () => { if (player.currentTime >= endMs / 1000) player.pause(); };
    intervalStops.set(player, stop);
    player.addEventListener('timeupdate', stop);
    player.currentTime = startMs / 1000;
    await player.play();
}
