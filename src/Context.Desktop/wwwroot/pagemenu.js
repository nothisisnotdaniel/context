// Job 1130: keeps the open More actions menu inside the window. place(button, menu, id) puts the menu (position: fixed)
// under its button with their right edges aligned, at least 8px from the window's left, right and top edges and ending
// above the status bar, where it scrolls by itself; with less than 160px below the button it moves up until it has
// 160px. It then shows the menu (app.css hides it until it has its place) and places it again on every window resize,
// every scroll and every change of the page header's size (the sidebars fold or open after a resize, which moves the
// button), until release(id). An unknown id does nothing.
(() => {
    const EDGE = 8;
    const GAP = 4;
    const MIN_HEIGHT = 160;
    const open = new Map();
    // The first y the menu may not reach: the status bar's top, or the window's end while no status bar shows.
    function floor() {
        const bar = document.querySelector('.status-bar');
        const box = bar ? bar.getBoundingClientRect() : null;
        return (box && box.height > 0 ? box.top : window.innerHeight) - EDGE;
    }
    function move(button, menu) {
        const pill = button.getBoundingClientRect();
        const bottom = floor();
        const top = Math.max(EDGE, Math.min(pill.bottom + GAP, bottom - MIN_HEIGHT));
        // A fixed box shrinks to the room right of its left edge, so it is measured at 0, not where it was last placed.
        menu.style.left = '0px';
        const width = menu.offsetWidth;
        const left = Math.max(EDGE, Math.min(pill.right, window.innerWidth - EDGE) - width);
        menu.style.top = `${top}px`;
        menu.style.left = `${left}px`;
        menu.style.maxHeight = `${Math.max(0, bottom - top)}px`;
        menu.style.visibility = 'visible';
    }
    function release(id) {
        const entry = open.get(id);
        if (entry) {
            window.removeEventListener('resize', entry.listener);
            window.removeEventListener('scroll', entry.listener, true);
            entry.observer.disconnect();
            open.delete(id);
        }
    }
    function place(button, menu, id) {
        release(id);
        if (!button || !menu) {
            return;
        }
        const listener = () => move(button, menu);
        // A scroll event doesn't bubble, so the panels' scrolls are heard in the capture phase.
        window.addEventListener('resize', listener);
        window.addEventListener('scroll', listener, true);
        const observer = new ResizeObserver(listener);
        observer.observe(button.closest('.editor-bar') ?? button);
        open.set(id, { listener, observer });
        move(button, menu);
    }
    window.ContextPageMenu = Object.freeze({ place, release });
})();
