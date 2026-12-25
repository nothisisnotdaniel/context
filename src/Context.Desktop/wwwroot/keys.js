// Job 948: prevents the browser's default (scrolling the page) for the keys a list handles itself, on one element
// only. prevent(element, id, keys) puts one keydown listener on the element, under id, replacing an earlier one; it
// calls preventDefault for a key in a copy of keys taken now and nothing else, so Blazor's own handlers still run and
// Tab, Enter, Escape and typing keep their default. release(id) removes that listener; an unknown id does nothing.
(() => {
    const listeners = new Map();
    function release(id) {
        const entry = listeners.get(id);
        if (entry) {
            entry.element.removeEventListener('keydown', entry.listener);
            listeners.delete(id);
        }
    }
    function prevent(element, id, keys) {
        release(id);
        const handled = new Set(Array.from(keys));
        const listener = event => {
            if (handled.has(event.key)) {
                event.preventDefault();
            }
        };
        element.addEventListener('keydown', listener);
        listeners.set(id, { element, listener });
    }
    window.ContextKeys = Object.freeze({ prevent, release });
})();
