// UI-3 shared component, EvidencePicture. A picture that cannot load is marked, and the
// component's stylesheet hides it: the box behind it (letters and one line of words)
// stays, and the browser's broken-picture frame never shows. Nothing is requested here
// except the picture the page already asked for.
const pictures = 'img.uic-pic-img';
let watching = false;

function mark(target, missing) {
    if (target instanceof HTMLImageElement && target.matches(pictures)) {
        target.toggleAttribute('data-uic-missing', missing);
    }
}

export function watch() {
    if (!watching) {
        watching = true;
        // error and load do not bubble: listen while they travel down.
        document.addEventListener('error', event => mark(event.target, true), true);
        document.addEventListener('load', event => mark(event.target, false), true);
    }

    // A picture that failed before this ran: ask for it once more, so its event comes.
    for (const picture of document.querySelectorAll(pictures)) {
        if (picture.complete && picture.naturalWidth === 0 && !picture.hasAttribute('data-uic-missing')) {
            picture.src = picture.src;
        }
    }
}
