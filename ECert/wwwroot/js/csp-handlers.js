// Shared listeners that replace inline event handlers now that script-src uses a nonce.
// Views opt in with data-* attributes; page-specific logic lives in the page's nonced script.
(function () {
    'use strict';

    document.addEventListener('click', function (event) {
        var target = event.target instanceof Element ? event.target : null;
        if (!target) return;

        if (target.closest('[data-csp-print]')) {
            window.print();
            return;
        }

        if (target.closest('[data-csp-close]')) {
            window.close();
        }
    });

    document.addEventListener('change', function (event) {
        var input = event.target;
        if (!(input instanceof HTMLInputElement) || input.type !== 'file') return;

        var targetId = input.getAttribute('data-csp-preview');
        if (!targetId) return;

        var preview = document.getElementById(targetId);
        if (!preview) return;

        if (input.files && input.files[0]) {
            var reader = new FileReader();
            reader.onload = function (e) {
                preview.src = e.target.result;
                preview.hidden = false;
            };
            reader.readAsDataURL(input.files[0]);
        } else {
            preview.hidden = true;
        }
    });

    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!(form instanceof HTMLFormElement)) return;

        var message = form.getAttribute('data-csp-confirm');
        if (message && !window.confirm(message)) {
            event.preventDefault();
        }
    });

    // Error events do not bubble, so listen in the capture phase. Two fallbacks mirror the
    // handlers they replaced: swap in a placeholder, or hide the logo and show its text.
    document.addEventListener('error', function (event) {
        var img = event.target;
        if (!(img instanceof HTMLImageElement)) return;

        var fallback = img.getAttribute('data-csp-fallback-src');
        if (fallback) {
            if (img.getAttribute('data-csp-fallback-applied') === 'true') return;
            img.setAttribute('data-csp-fallback-applied', 'true');
            img.src = fallback;
            return;
        }

        if (img.hasAttribute('data-csp-hide-on-error')) {
            img.style.display = 'none';
            if (img.nextElementSibling && img.parentElement) {
                img.parentElement.classList.add('brand-text-only');
            }
        }
    }, true);
})();
