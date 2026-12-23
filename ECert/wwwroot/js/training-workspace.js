// Pointer shortcuts supplement (never replace) the normal named links on each entry.
'use strict';

document.addEventListener('click', event => {
    if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
        return;

    const element = event.target;
    if (!(element instanceof Element)) return;

    const toggle = element.closest('[data-tw-summary]');
    if (toggle) {
        const panel = document.getElementById(toggle.dataset.twSummary);
        if (panel) {
            panel.hidden = !panel.hidden;
            toggle.setAttribute('aria-expanded', String(!panel.hidden));
        }
        return;
    }
    if (element.closest('a, button, input, select, textarea, label, summary, form, [contenteditable], [data-tw-no-nav]'))
        return;

    const target = element.closest('[data-tw-target]')?.dataset.twTarget;
    if (target && !window.getSelection()?.toString())
        window.location.assign(target);
});

document.addEventListener('keydown', event => {
    if (event.key !== 'Escape' || !(event.target instanceof Element)) return;
    const menu = event.target.closest('.tw-more[open]');
    if (!menu) return;
    menu.open = false;
    menu.querySelector('summary')?.focus();
});
