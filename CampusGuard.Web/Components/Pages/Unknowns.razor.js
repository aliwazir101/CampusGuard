// UI-3, Unknown faces. One small thing the server cannot do: on a narrow screen the
// chosen face sits below the gallery, so after a choice the page moves to it. On a
// wide screen the two are side by side and nothing moves.
export function reveal(id) {
    const target = document.getElementById(id);
    if (!target || !window.matchMedia('(max-width: 1100px)').matches) {
        return;
    }

    const calm = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    target.scrollIntoView({ behavior: calm ? 'auto' : 'smooth', block: 'start' });
    target.focus({ preventScroll: true });
}
