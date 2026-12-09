// UI-2: keeps Tab inside an open dialog and returns the focus to the element that
// opened it. No storage, no network, nothing from another host.

const tabbable = [
    'a[href]', 'button:not([disabled])', 'input:not([disabled]):not([type="hidden"])',
    'select:not([disabled])', 'textarea:not([disabled])', '[tabindex]:not([tabindex="-1"])'
].join(',');

const engaged = new Map();
let lastOutside = null;
let watching = false;

function inTrap(element) {
    return element instanceof Element && element.closest('[data-uic-trap]') !== null;
}

// Remember the last element that had the focus outside every trap: that is the opener.
export function watch() {
    if (watching) return;
    watching = true;

    document.addEventListener('focusin', event => {
        const target = event.target;
        if (target instanceof HTMLElement && !inTrap(target)) lastOutside = target;
    }, true);

    document.addEventListener('focusout', event => {
        // The focus went nowhere (a click on empty page): there is no opener to return to.
        if (event.relatedTarget === null && !inTrap(event.target) && document.hasFocus()) lastOutside = null;
    }, true);

    const now = document.activeElement;
    if (now instanceof HTMLElement && now !== document.body && !inTrap(now)) lastOutside = now;
}

// What Tab can reach: visible, and not taken out of the Tab order (tabindex="-1").
function stops(root) {
    return Array.from(root.querySelectorAll(tabbable))
        .filter(element => element.tabIndex >= 0 && element.getClientRects().length > 0);
}

export function engage(id, autoFocus) {
    watch();
    const root = document.querySelector('[data-uic-trap="' + id + '"]');
    if (!root || engaged.has(id)) return;

    const opener = lastOutside && document.contains(lastOutside) ? lastOutside : null;

    const onKeyDown = event => {
        if (event.key !== 'Tab') return;

        const list = stops(root);
        if (list.length === 0) {
            event.preventDefault();
            return;
        }

        const first = list[0];
        const last = list[list.length - 1];
        const active = document.activeElement;

        if (!root.contains(active)) {
            event.preventDefault();
            first.focus();
        } else if (event.shiftKey && active === first) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && active === last) {
            event.preventDefault();
            first.focus();
        }
    };

    document.addEventListener('keydown', onKeyDown, true);
    engaged.set(id, { opener, onKeyDown });

    if (autoFocus) {
        const target = root.querySelector('[data-uic-first]') || stops(root)[0];
        if (target) target.focus();
    }
}

export function release(id) {
    const entry = engaged.get(id);
    if (!entry) return;

    engaged.delete(id);
    document.removeEventListener('keydown', entry.onKeyDown, true);

    const opener = entry.opener;
    if (opener && document.contains(opener) && typeof opener.focus === 'function') {
        opener.focus();
    }
}
