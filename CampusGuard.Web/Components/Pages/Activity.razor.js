// UI-2, All activity: the page's choices in this browser (Top N of each panel, cards
// or compact, the device chip). One localStorage item; nothing about a person. Storage
// can be switched off or full: then the choices last until the page is left.
const key = 'campusguard.activity.v1';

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
