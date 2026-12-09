// UI-2, All activity. Two small things the server cannot do.
//
// 1. The page's choices in this browser (Top N of each panel, cards or compact, the
//    device chip). One localStorage item; nothing about a person. Storage can be
//    switched off or full: then the choices last until the page is left.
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

// 2. A snapshot or plate crop that cannot load (the file is gone) is marked, and the
//    page's stylesheet hides it: the box with the initials, or the plate text, stays,
//    and the browser's broken-picture frame never shows. Nothing is requested here
//    except the picture the page already asked for.
const pictures = '.act-photo-img, .act-crop';
let watching = false;

function mark(target, missing) {
    if (target instanceof HTMLImageElement && target.matches(pictures)) {
        target.toggleAttribute('data-act-missing', missing);
    }
}

export function watchPictures() {
    if (!watching) {
        watching = true;
        // error and load do not bubble: listen while they travel down.
        document.addEventListener('error', event => mark(event.target, true), true);
        document.addEventListener('load', event => mark(event.target, false), true);
    }

    // A picture that failed before this ran: ask for it once more, so its event comes.
    for (const picture of document.querySelectorAll(pictures)) {
        if (picture.complete && picture.naturalWidth === 0 && !picture.hasAttribute('data-act-missing')) {
            picture.src = picture.src;
        }
    }
}
