// On-screen PIN keypad for the Unlock page (static SSR). Without this script the keypad stays hidden and the
// field takes typed digits as usual; with it, the keypad shows and its keys type into the field.
(function () {
    if (window.hsPinPad) {
        window.hsPinPad.show();
        return;
    }

    function show() {
        document.querySelectorAll('[data-pin-pad]').forEach(function (pad) { pad.hidden = false; });
    }

    function inputFor(element) {
        var form = element.closest('[data-pin-pad-form]');
        return form ? form.querySelector('[data-pin-pad-input]') : null;
    }

    // One listener on the document, so it keeps working however the page's markup arrived.
    document.addEventListener('click', function (event) {
        var key = event.target.closest('[data-pin-digit], [data-pin-back]');
        if (!key) {
            return;
        }

        var input = inputFor(key);
        if (!input) {
            return;
        }

        if (key.hasAttribute('data-pin-back')) {
            input.value = input.value.slice(0, -1);
        } else if (input.value.length < (input.maxLength > 0 ? input.maxLength : 12)) {
            input.value += key.getAttribute('data-pin-digit');
        }
    });

    window.hsPinPad = { show: show };
    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', show);
    } else {
        show();
    }

    if (window.Blazor && typeof window.Blazor.addEventListener === 'function') {
        window.Blazor.addEventListener('enhancedload', show);
    }
})();
