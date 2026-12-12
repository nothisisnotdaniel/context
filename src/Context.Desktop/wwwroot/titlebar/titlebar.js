// The Windows title bar's page side (job 583), hand-written, no packages. .NET calls ContextTitleBar.start(inset, ref)
// once, and only when the window draws Context's .top-bar in place of the system title bar. It sets --caption-inset
// (the caption buttons' width in CSS pixels) on the root element, then reports the layout to ref.OnTitleBar as JSON:
// the .top-bar rect (null without one), the rects of its buttons and inputs and of open popovers and dialogs, the
// viewport width, devicePixelRatio and the computed background and text colours of what lies under the caption
// buttons (the right column in most layouts, not always .top-bar), so the buttons read on it in every theme. .NET
// turns that into the window's drag strips and caption button colours. It reports on start, on resize, when
// devicePixelRatio changes, when .top-bar or one of its children changes size, when a popover or dialog opens or
// closes, after ContextEditor.setTheme and when the OS colour scheme changes; at most once per frame, and only when
// the layout changed. It reads geometry and colours only and never writes markup.
(function () {
    'use strict';

    // What is clickable inside the bar: never part of a drag strip.
    var HOLES = '.top-bar button, .top-bar input, .top-bar select, .top-bar a, .top-bar [role="button"], '
        + '.top-bar [tabindex]';
    // Open popovers, their click-away backdrops and dialogs: while one is open a click must reach the page.
    var POPOVERS = '[class*="-backdrop"], [class*="-pop"], .page-menu, [role="dialog"], [role="menu"]';
    // The most holes one report carries (TitleBarLayout.MaxHoles).
    var MAX_HOLES = 200;

    var ref = null;
    var captionInset = 0;
    var pending = false;
    var lastSent = '';
    var resizeObserver = null;
    var observedBar = null;
    var ratioQuery = null;

    function rectOf(element) {
        var r = element.getBoundingClientRect();
        return { x: r.left, y: r.top, width: r.width, height: r.height };
    }

    function addHoles(holes, elements) {
        for (var i = 0; i < elements.length && holes.length < MAX_HOLES; i++) {
            var rect = rectOf(elements[i]);
            if (rect.width > 0 && rect.height > 0) {
                holes.push(rect);
            }
        }
    }

    function layout() {
        var bar = document.querySelector('.top-bar');
        var holes = [];
        if (bar) {
            addHoles(holes, document.querySelectorAll(HOLES));
        }
        addHoles(holes, document.querySelectorAll(POPOVERS));
        var colours = coloursUnderCaption(bar);
        return {
            bar: bar ? rectOf(bar) : null,
            holes: holes,
            viewportWidth: window.innerWidth,
            devicePixelRatio: window.devicePixelRatio || 1,
            background: colours.background,
            text: colours.text
        };
    }

    // True for a computed colour that is fully transparent ("transparent" or alpha 0).
    function transparent(colour) {
        return colour === 'transparent' || /^rgba\(.*,\s*0(\.0+)?\s*\)$/.test(colour)
            || /\/\s*0(\.0+)?%?\s*\)$/.test(colour);
    }

    // The background and text colours behind the middle of the caption buttons: the first element up from the one
    // there that paints a background; .top-bar (or the body) when nothing does or nothing is there.
    function coloursUnderCaption(bar) {
        var element = captionInset > 0
            ? document.elementFromPoint(window.innerWidth - captionInset / 2, 16)
            : null;
        var start = element || bar || document.body;
        for (var node = start; node instanceof Element; node = node.parentElement) {
            var style = window.getComputedStyle(node);
            if (!transparent(String(style.backgroundColor))) {
                return { background: String(style.backgroundColor), text: String(style.color) };
            }
        }
        var fallback = window.getComputedStyle(bar || document.body);
        return { background: String(fallback.backgroundColor), text: String(fallback.color) };
    }

    // Watches the current .top-bar and its children for size changes; a new bar element replaces the old one.
    function observeBar() {
        var bar = document.querySelector('.top-bar');
        if (bar === observedBar || !resizeObserver) {
            return;
        }
        resizeObserver.disconnect();
        observedBar = bar;
        if (bar) {
            resizeObserver.observe(bar);
            for (var i = 0; i < bar.children.length; i++) {
                resizeObserver.observe(bar.children[i]);
            }
        }
    }

    function report() {
        pending = false;
        if (!ref) {
            return;
        }
        observeBar();
        var text = JSON.stringify(layout());
        if (text === lastSent) {
            return;
        }
        lastSent = text;
        ref.invokeMethodAsync('OnTitleBar', text).catch(function () {
            // The app is closing or refused it; the next change reports again.
            lastSent = '';
        });
    }

    function schedule() {
        if (pending) {
            return;
        }
        pending = true;
        window.requestAnimationFrame(report);
    }

    // True for an element that is or holds the bar or a popover.
    function matters(node) {
        if (!(node instanceof Element)) {
            return false;
        }
        var selector = POPOVERS + ', .top-bar';
        return node.matches(selector) || node.querySelector(selector) !== null;
    }

    // Only changes in the bar, popovers and dialogs, and the page's top level count; editing a note does not.
    function relevant(records) {
        for (var i = 0; i < records.length; i++) {
            var record = records[i];
            var target = record.target instanceof Element ? record.target : record.target.parentElement;
            if (target && (target.closest('.top-bar') || target.matches('body, app'))) {
                return true;
            }
            for (var a = 0; a < record.addedNodes.length; a++) {
                if (matters(record.addedNodes[a])) {
                    return true;
                }
            }
            for (var r = 0; r < record.removedNodes.length; r++) {
                if (matters(record.removedNodes[r])) {
                    return true;
                }
            }
        }
        return false;
    }

    // devicePixelRatio has no event: a query for the current ratio fires once it changes, then a new one is made.
    function watchRatio() {
        if (ratioQuery) {
            ratioQuery.removeEventListener('change', ratioChanged);
        }
        ratioQuery = window.matchMedia('(resolution: ' + (window.devicePixelRatio || 1) + 'dppx)');
        ratioQuery.addEventListener('change', ratioChanged);
    }

    function ratioChanged() {
        watchRatio();
        schedule();
    }

    // ContextEditor is frozen; the page gets a frozen copy whose setTheme reports after the theme is applied.
    function followSetTheme() {
        var editor = globalThis.ContextEditor;
        if (!editor || typeof editor.setTheme !== 'function') {
            return;
        }
        var setTheme = editor.setTheme;
        globalThis.ContextEditor = Object.freeze(Object.assign({}, editor, {
            setTheme: function (name, overrides) {
                var result = setTheme(name, overrides);
                schedule();
                return result;
            }
        }));
    }

    function start(inset, dotNetRef) {
        if (ref || !dotNetRef || typeof dotNetRef.invokeMethodAsync !== 'function') {
            return;
        }
        ref = dotNetRef;
        var width = typeof inset === 'number' && isFinite(inset) && inset > 0 && inset < 1000 ? inset : 0;
        captionInset = width;
        document.documentElement.style.setProperty('--caption-inset', width + 'px');

        window.addEventListener('resize', schedule);
        watchRatio();
        window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', schedule);
        resizeObserver = new ResizeObserver(schedule);
        new MutationObserver(function (records) {
            if (relevant(records)) {
                schedule();
            }
        }).observe(document.body, { childList: true, subtree: true });
        new MutationObserver(schedule).observe(document.documentElement, {
            attributes: true,
            attributeFilter: ['data-theme']
        });
        followSetTheme();
        schedule();
    }

    globalThis.ContextTitleBar = Object.freeze({ start: start });
})();
