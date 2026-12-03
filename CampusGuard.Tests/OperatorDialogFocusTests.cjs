// Synthetic DOM unit tests for the production keyboard lifecycle. These do
// not establish browser layout, computed CSS contrast or assistive-tech support.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function fixture() {
    let reconcile;
    const listeners = {};
    const document = {
        body: {}, activeElement: null, dialogs: [],
        querySelectorAll() { return this.dialogs.filter(d => d.isConnected); },
        addEventListener(name, handler) { listeners[name] = handler; }
    };
    function element(options = {}) {
        return {
            isConnected: true, disabled: false, tabIndex: 0, hidden: false,
            closest() { return this.hidden; },
            getClientRects() { return this.hidden ? [] : [{}]; },
            focus() { document.activeElement = this; },
            ...options
        };
    }
    const opener = element(); opener.focus();
    const context = { document, getComputedStyle: () => ({ visibility: 'visible' }),
        MutationObserver: class { constructor(callback) { reconcile = callback; } observe() {} }
    };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../CampusGuard.Web/wwwroot/js/operator-dialogs.js'), 'utf8'), context);
    function open() {
        const first = element(), disabled = element({ disabled: true }), last = element();
        const dialog = element({ tabIndex: -1, items: [first, disabled, last],
            querySelectorAll() { return this.items; },
            querySelector() { return first; },
            contains(item) { return item === this || this.items.includes(item); }
        });
        first.click = () => { dialog.isConnected = false; reconcile(); };
        document.dialogs.push(dialog); reconcile();
        return { dialog, first, last, disabled };
    }
    function key(key, shiftKey = false) {
        const e = { key, shiftKey, prevented: false, preventDefault() { this.prevented = true; }, stopPropagation() {} };
        listeners.keydown(e); return e;
    }
    return { document, opener, open, key, reconcile };
}

test('dialog opens with focus, wraps in both directions and closes through its component action', () => {
    const f = fixture(), d = f.open();
    assert.equal(f.document.activeElement, d.first);
    f.key('Tab', true); assert.equal(f.document.activeElement, d.last);
    f.key('Tab'); assert.equal(f.document.activeElement, d.first);
    f.key('Escape'); assert.equal(d.dialog.isConnected, false);
    assert.equal(f.document.activeElement, f.opener);
});

test('disabled and hidden controls cannot become focus targets', () => {
    const f = fixture(), d = f.open();
    d.first.hidden = true; f.opener.focus();
    f.key('Tab'); assert.equal(f.document.activeElement, d.last);
    assert.notEqual(f.document.activeElement, d.disabled);
});

test('nested dialog restores parent focus then original invoker', () => {
    const f = fixture(), parent = f.open(), child = f.open();
    f.key('Escape'); assert.equal(f.document.activeElement, parent.first);
    assert.equal(child.dialog.isConnected, false);
    f.key('Escape'); assert.equal(f.document.activeElement, f.opener);
});

test('Escape does not bypass a disabled component close action', () => {
    const f = fixture(), d = f.open(); d.first.disabled = true;
    assert.equal(f.key('Escape').prevented, false);
    assert.equal(d.dialog.isConnected, true);
});

test('no focusable controls retains focus inside dialog', () => {
    const f = fixture(), d = f.open(); d.dialog.items.forEach(x => x.disabled = true);
    f.key('Tab'); assert.equal(f.document.activeElement, d.dialog);
});

test('navigation removes invoker without restoring focus to detached content', () => {
    const f = fixture(), d = f.open(); f.opener.isConnected = false;
    f.opener.focus = () => assert.fail('detached invoker was focused');
    d.dialog.isConnected = false; f.reconcile();
    assert.equal(f.key('Tab').prevented, false);
});

test('theme initialization tolerates unavailable storage and preserves valid saved theme', () => {
    const app = fs.readFileSync(path.join(__dirname, '../CampusGuard.Web/Components/App.razor'), 'utf8');
    const script = app.match(/<script>([\s\S]*?)<\/script>/)[1];
    for (const saved of ['light', 'dark', 'invalid', null, 'throws']) {
        let actual;
        vm.runInNewContext(script, { localStorage: { getItem() { if (saved === 'throws') throw Error('blocked'); return saved; } },
            document: { documentElement: { setAttribute(key, value) { assert.equal(key, 'data-theme'); actual = value; } } }
        });
        assert.equal(actual, saved === 'dark' ? 'dark' : 'light');
    }
});
