// P1: places an open "..." menu next to its button in the window, so a table's
// scroll box does not cut it off. Under the button, right-aligned; above it when
// there is no room below. Follows the button while the page scrolls.
// No storage, no network, nothing from another host.

let active = null;

function position(button, list) {
    if (!document.contains(button) || !document.contains(list)) {
        unplace();
        return;
    }

    const rect = button.getBoundingClientRect();
    const width = list.offsetWidth;
    const height = list.offsetHeight;
    const gap = 4;

    let top = rect.bottom + gap;
    if (top + height > window.innerHeight - gap && rect.top - gap - height >= gap) {
        top = rect.top - gap - height;
    }

    let left = rect.right - width;
    left = Math.max(gap, Math.min(left, window.innerWidth - width - gap));

    list.style.position = 'fixed';
    list.style.top = Math.round(top) + 'px';
    list.style.left = Math.round(left) + 'px';
    list.style.right = 'auto';
}

export function place(button, list) {
    unplace();
    if (!button || !list) return;

    const follow = () => position(button, list);
    window.addEventListener('scroll', follow, true);
    window.addEventListener('resize', follow);
    active = follow;
    follow();
}

export function unplace() {
    if (!active) return;
    window.removeEventListener('scroll', active, true);
    window.removeEventListener('resize', active);
    active = null;
}
