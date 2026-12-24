// Small speed-ups for the finance pages; every page works without them.
(function () {
    'use strict';

    var search = document.querySelector('[data-fin-hotkey]');
    // Autofocus only with a real keyboard, so phones do not open the keyboard over the page.
    if (search && window.matchMedia('(pointer: fine)').matches && !search.value) search.focus();

    document.addEventListener('keydown', function (event) {
        if (event.key !== '/' || !search) return;
        if (/^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName)) return;
        event.preventDefault();
        search.focus();
    });

    document.addEventListener('click', function (event) {
        var button = event.target instanceof Element && event.target.closest('[data-fin-fill]');
        if (!button) return;
        var input = document.querySelector(button.getAttribute('data-fin-target'));
        if (input) input.value = button.getAttribute('data-fin-fill');
    });

    document.addEventListener('input', function (event) {
        var box = event.target;
        if (!(box instanceof HTMLInputElement) || !box.hasAttribute('data-fin-filter')) return;
        var term = box.value.trim().toLowerCase();
        document.querySelectorAll(box.getAttribute('data-fin-filter') + ' > li').forEach(function (row) {
            row.hidden = term !== '' && row.textContent.toLowerCase().indexOf(term) === -1;
        });
    });

    // A double tap must not submit a money form twice.
    document.addEventListener('submit', function (event) {
        var form = event.target;
        if (!(form instanceof HTMLFormElement) || !form.hasAttribute('data-fin-once')) return;
        if (event.defaultPrevented) return;
        var button = form.querySelector('[type="submit"]');
        if (button) window.setTimeout(function () { button.disabled = true; }, 0);
    });
})();
