// Keyboard shortcuts for HomeSpeaker: Space play/stop, → next, ↑/↓ volume, S stop, R repeat.
// They only apply when nothing else wants the key: a focused button, link, field or slider keeps its own
// behaviour (Space presses a button, arrows move a slider or scroll a list), as does an open dialog or menu,
// and a page's own shortcut handler can claim a key first by calling preventDefault().
window.homeSpeakerKeyboard = (function () {
    let dotnetHelper = null;

    const interactiveSelector = [
        'a[href]', 'button', 'input', 'select', 'textarea', 'summary', 'audio', 'video',
        '[contenteditable]:not([contenteditable="false"])',
        '[role="button"]', '[role="slider"]', '[role="tab"]', '[role="menuitem"]', '[role="option"]',
        '[role="checkbox"]', '[role="switch"]', '[role="radio"]', '[role="spinbutton"]', '[role="textbox"]',
        '[role="listbox"]', '[role="combobox"]'
    ].join(',');

    function isInteractive(target) {
        if (!(target instanceof Element)) return false;
        return !!target.closest(interactiveSelector);
    }

    function modalOpen() {
        // A native modal dialog (not Blazor's reconnect pill), or an open app menu.
        return !!document.querySelector('dialog[open]:not(#components-reconnect-modal), .hs-menu-scrim, [aria-modal="true"]');
    }

    function focusIsOnPage(target) {
        return target === document.body || target === document.documentElement || target === null;
    }

    function invoke(method) {
        if (!dotnetHelper) return;
        dotnetHelper.invokeMethodAsync(method).catch(function () { /* circuit gone */ });
    }

    function onKeyDown(event) {
        if (event.defaultPrevented || event.ctrlKey || event.altKey || event.metaKey || (event.repeat && event.key === ' ')) return;
        const target = event.target;
        if (isInteractive(target) || (target instanceof Element && target.isContentEditable) || modalOpen()) return;
        // Idle screens (photos, night clock) swallow the key that wakes them (idleController).
        if (window.idleController && window.idleController.mode && window.idleController.mode() !== 'active') return;

        let method = null;
        switch (event.key) {
            case ' ':
                method = 'OnPlayPause';
                break;
            case 's':
            case 'S':
                method = 'OnStop';
                break;
            case 'r':
            case 'R':
                method = 'OnToggleRepeat';
                break;
            case 'ArrowRight':
                // Arrows scroll the page or move within a widget, so only take them when focus is on the page itself.
                if (focusIsOnPage(target)) method = 'OnSkipForward';
                break;
            case 'ArrowUp':
                if (focusIsOnPage(target)) method = 'OnVolumeUp';
                break;
            case 'ArrowDown':
                if (focusIsOnPage(target)) method = 'OnVolumeDown';
                break;
        }

        if (!method) return;
        event.preventDefault();
        invoke(method);
    }

    document.addEventListener('keydown', onKeyDown);

    return {
        // Called on every circuit start; only the newest circuit's helper receives shortcuts, and the
        // listener itself is added once per page load.
        init: function (helper) {
            dotnetHelper = helper;
        },
        dispose: function () {
            dotnetHelper = null;
        }
    };
})();
