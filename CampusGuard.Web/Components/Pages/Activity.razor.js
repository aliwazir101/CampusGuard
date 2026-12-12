// UI-2, All activity: the page's choices in this browser (Top N, rows or cards, the
// device chip). One localStorage item; nothing about a person. Storage can be
// switched off or full: then the choices last until the page is left.
// P4: a new key, so a browser that remembered the old default (cards) opens on rows.
// Pictures are EvidencePicture's own business now (its script hides a missing one).
const key = 'campusguard.activity.v2';

export function read() {
    try {
        return localStorage.getItem(key);
    } catch {
        return null;
    }
}

export function write(value) {
    try {
        localStorage.setItem(key, value);
    } catch {
        // Storage unavailable: nothing to remember.
    }
}
