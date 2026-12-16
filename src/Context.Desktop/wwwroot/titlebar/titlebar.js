// The Windows title bar's page side (job 583), hand-written, no packages. .NET calls
// ContextTitleBar.start(inset, height, ref) once, and only when the window draws Context's .top-bar in place of the
// system title bar. It sets --caption-inset and --caption-height (the caption buttons' width and height in CSS pixels)
// on the root element, so the top bar's row on the frame is at least as tall as the buttons, which sit at its right
// end (job 695; before, the right column started below them), then reports the layout to ref.OnTitleBar as JSON:
// the .top-bar rect (null without one), the rects of its buttons and inputs, of the right column's resize separator
// and of open popovers and dialogs, the viewport width, devicePixelRatio and the
// frame's computed background and text colours, so the buttons read on the frame in every theme. .NET turns that
// into the window's drag strips and caption button colours. It reports on start, on resize, when
// devicePixelRatio changes, when .top-bar or one of its children changes size, when a popover or dialog opens or
// closes, after ContextEditor.setTheme and when the OS colour scheme changes; at most once per frame, and only when
// the layout changed. It reads geometry and colours only and never writes markup.
(function () {
    'use strict';

    // What is clickable inside the bar: never part of a drag strip.
    var HOLES = '.top-bar button, .top-bar input, .top-bar select, .top-bar a, .top-bar [role="button"], '
        + '.top-bar [tabindex]';
    // The right column's resize separator: never a drag strip (job 695: it starts below the top bar's row now).
    var SEPARATOR = '.layout > .right-resizer';
    // Open popovers, their click-away backdrops and dialogs: while one is open a click must reach the page.
    var POPOVERS = '[class*="-backdrop"], [class*="-pop"], .page-menu, [role="dialog"], [role="menu"]';
    // The most holes one report carries (TitleBarLayout.MaxHoles).
    var MAX_HOLES = 200;

    var ref = null;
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
        addHoles(holes, document.querySelectorAll(SEPARATOR));
        addHoles(holes, document.querySelectorAll(POPOVERS));
        var colours = frameColours();
        return {
            bar: bar ? rectOf(bar) : null,
            holes: holes,
            viewportWidth: window.innerWidth,
            devicePixelRatio: window.devicePixelRatio || 1,
            background: colours.background,
            text: colours.text
        };
    }

    // The window frame's colours, which the caption buttons sit on: the background of .layout (the frame) and the
    // body's text colour (the frame's text in every theme, Cream's light one too); the body's background without
    // .layout.
    function frameColours() {
        var frame = document.querySelector('.layout') || document.body;
        return {
            background: String(window.getComputedStyle(frame).backgroundColor),
            text: String(window.getComputedStyle(document.body).color)
        };
    }

    // A finite number in (0, max) as a CSS pixel length; 0 for anything else.
    function pixels(value, max) {
        return typeof value === 'number' && isFinite(value) && value > 0 && value < max ? value : 0;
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

    function start(inset, height, dotNetRef) {
        if (ref || !dotNetRef || typeof dotNetRef.invokeMethodAsync !== 'function') {
            return;
        }
        ref = dotNetRef;
        var root = document.documentElement.style;
        root.setProperty('--caption-inset', pixels(inset, 1000) + 'px');
        root.setProperty('--caption-height', pixels(height, 100) + 'px');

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
