// Opt-in focus management only. Closing still uses each component's existing
// dismissal handler, so activation, saving and visitor rules remain in Blazor.
(() => {
    const selector = '[data-cg-dialog][aria-modal="true"]';
    const focusable = 'button:not(:disabled), a[href], input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])';
    const stack = [];
    const visible = element => element.isConnected && !element.closest('[hidden], [inert]') &&
        element.getClientRects().length > 0 && getComputedStyle(element).visibility !== 'hidden';
    const controls = dialog => Array.from(dialog.querySelectorAll(focusable))
        .filter(element => !element.disabled && element.tabIndex >= 0 && visible(element));

    function synchronize() {
        while (stack.length && !stack[stack.length - 1].dialog.isConnected) {
            const closed = stack.pop();
            if (closed.opener?.isConnected && visible(closed.opener)) closed.opener.focus();
        }
        for (const dialog of document.querySelectorAll(selector)) {
            if (stack.some(item => item.dialog === dialog)) continue;
            stack.push({ dialog, opener: document.activeElement });
            (controls(dialog)[0] || dialog).focus();
        }
    }

    document.addEventListener('keydown', event => {
        const dialog = stack[stack.length - 1]?.dialog;
        if (!dialog?.isConnected) return;
        if (event.key === 'Escape') {
            const close = dialog.querySelector('[data-dialog-close]');
            if (close && !close.disabled) {
                event.preventDefault();
                event.stopPropagation();
                close.click();
            }
        } else if (event.key === 'Tab') {
            const items = controls(dialog);
            const first = items[0] || dialog;
            const last = items[items.length - 1] || dialog;
            if (!dialog.contains(document.activeElement) || !items.length) {
                event.preventDefault();
                (event.shiftKey ? last : first).focus();
            } else if (event.shiftKey && (document.activeElement === first || document.activeElement === dialog)) {
                event.preventDefault(); last.focus();
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault(); first.focus();
            }
        }
    }, true);
    // Reconcile once per Blazor DOM mutation batch. No polling or server calls.
    new MutationObserver(synchronize).observe(document.body, { childList: true, subtree: true });
    synchronize();
})();
