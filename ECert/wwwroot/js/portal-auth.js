// Portal auth screens: password reveal and the resend cooldown.
(function () {
    'use strict';

    document.querySelectorAll('[data-toggle-password]').forEach(function (button) {
        var input = document.getElementById(button.getAttribute('data-toggle-password'));
        if (!input) return;

        button.addEventListener('click', function () {
            var reveal = input.type === 'password';
            input.type = reveal ? 'text' : 'password';
            button.setAttribute('aria-pressed', reveal ? 'true' : 'false');
            button.setAttribute('aria-label', reveal ? 'إخفاء كلمة المرور' : 'إظهار كلمة المرور');

            var icon = button.querySelector('i');
            if (icon) icon.className = reveal ? 'bi bi-eye-slash' : 'bi bi-eye';
        });
    });

    document.querySelectorAll('[data-resend]').forEach(function (form) {
        var button = form.querySelector('[data-resend-button]');
        if (!button) return;

        var hint = form.querySelector('[data-resend-hint]');
        var counter = form.querySelector('[data-resend-count]');
        var seconds = parseInt(form.getAttribute('data-seconds'), 10) || 60;
        var storageKey = 'pt_resend_' + (form.getAttribute('data-key') || 'default');
        var deadline = 0;

        try {
            var stored = parseInt(window.sessionStorage.getItem(storageKey), 10);
            if (!isNaN(stored) && stored > Date.now()) deadline = stored;
        } catch (e) { /* storage can be blocked */ }

        if (!deadline) {
            deadline = Date.now() + seconds * 1000;
            try { window.sessionStorage.setItem(storageKey, String(deadline)); } catch (e) { }
        }

        function tick() {
            var remaining = Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
            button.disabled = remaining > 0;
            if (hint) hint.hidden = remaining === 0;
            if (counter && remaining > 0) counter.textContent = String(remaining);
            return remaining;
        }

        if (tick() > 0) {
            var timer = window.setInterval(function () {
                if (tick() === 0) window.clearInterval(timer);
            }, 1000);
        }

        form.addEventListener('submit', function () {
            button.disabled = true;
            try { window.sessionStorage.setItem(storageKey, String(Date.now() + seconds * 1000)); } catch (e) { }
        });
    });
})();
