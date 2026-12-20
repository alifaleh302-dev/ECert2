(() => {
    const panes = document.getElementById('identityQueuePanes');
    const list = document.getElementById('identityQueueList');
    const controls = document.getElementById('identityQueueControls');
    const dock = document.getElementById('identityReviewDock');
    const dialog = document.getElementById('identityReviewDialog');
    const feedback = document.getElementById('identityReviewFeedback');
    if (!panes || !list || !controls || !dock || !dialog?.showModal || !feedback) return;

    const mobile = matchMedia('(max-width: 767.98px)');
    const topbar = document.querySelector('.admin-topbar');
    const storageKey = 'ecert:identity-review:return-position';
    const queueUrl = location.pathname + location.search;
    let trigger;
    let activeRow;
    let controller;
    let backdropPointerDown = false;
    let frame = 0;

    function sizeQueue() {
        if (frame) return;
        frame = requestAnimationFrame(() => {
            frame = 0;
            if (mobile.matches) return;
            if (topbar) controls.style.setProperty('--identity-topbar-height', `${topbar.offsetHeight}px`);
            const top = panes.getBoundingClientRect().top;
            const topbarHeight = topbar?.offsetHeight ?? 0;
            const minimum = Math.min(480, Math.max(300, window.innerHeight - topbarHeight - controls.offsetHeight - 44));
            const available = Math.floor(window.innerHeight - top - 20);
            // Cap the panel so it can't fill the area occupied by sticky controls.
            const limit = Math.floor(window.innerHeight - controls.getBoundingClientRect().bottom - 28);
            panes.style.setProperty('--identity-pane-height', `${Math.max(minimum, Math.min(available, limit))}px`);
        });
    }

    function revealDesktopWorkspace() {
        requestAnimationFrame(() => {
            if (dock.hidden || mobile.matches) return;
            const bottom = panes.getBoundingClientRect().bottom;
            const room = controls.getBoundingClientRect().top - (topbar?.getBoundingClientRect().bottom ?? 0);
            const offset = Math.min(bottom - window.innerHeight + 16, room);
            if (offset > 0) window.scrollBy({ top: Math.ceil(offset), behavior: 'instant' });
        });
    }

    const resizeObserver = new ResizeObserver(sizeQueue);
    resizeObserver.observe(controls);
    if (topbar) resizeObserver.observe(topbar);
    window.addEventListener('resize', sizeQueue, { passive: true });
    window.addEventListener('scroll', sizeQueue, { passive: true });
    sizeQueue();

    function visibleTrigger(row) {
        const id = row.dataset.reviewRow;
        const rows = panes.querySelectorAll(`[data-review-row="${CSS.escape(id)}"]`);
        return Array.from(rows).map(el => el.querySelector('[data-review-url]'))
            .find(link => link?.getClientRects().length);
    }

    function clearSelection() {
        if (!activeRow) return;
        const id = activeRow.dataset.reviewRow;
        panes.querySelectorAll(`[data-review-row="${CSS.escape(id)}"]`).forEach(row => {
            row.classList.remove('is-reviewing');
            row.querySelectorAll('[data-review-url][aria-current]').forEach(link => link.removeAttribute('aria-current'));
        });
    }

    function closeReview(restoreFocus = true) {
        controller?.abort();
        controller = undefined;
        const nextFocus = trigger?.getClientRects().length ? trigger : activeRow && visibleTrigger(activeRow);
        clearSelection();
        activeRow = undefined;
        trigger = undefined;
        backdropPointerDown = false;
        if (dialog.open) dialog.close();
        dialog.replaceChildren();
        dock.replaceChildren();
        dock.hidden = true;
        panes.classList.remove('has-identity-review');
        sizeQueue();
        if (restoreFocus) nextFocus?.focus({ preventScroll: true });
    }

    function showFeedback(host, link, error = false) {
        host.replaceChildren(feedback.content.cloneNode(true));
        if (error) {
            host.querySelector('[data-review-message]').textContent = 'تعذّر تحميل بيانات هذا الطلب.';
            host.querySelector('[data-review-retry]').hidden = false;
            const fallback = host.querySelector('[data-review-fallback]');
            fallback.href = link.href;
            fallback.hidden = false;
        }
        host.querySelector('[data-review-close]').focus({ preventScroll: true });
    }

    async function openReview(link) {
        const row = link.closest('[data-review-row]');
        if (!row) return;
        controller?.abort();
        clearSelection();
        trigger = link;
        activeRow = row;
        panes.querySelectorAll(`[data-review-row="${CSS.escape(row.dataset.reviewRow)}"]`).forEach(match => {
            match.classList.add('is-reviewing');
        });
        link.setAttribute('aria-current', 'true');

        const host = mobile.matches ? dialog : dock;
        if (host === dialog && !dialog.open) dialog.showModal();
        if (host === dock) {
            dock.hidden = false;
            panes.classList.add('has-identity-review');
        }
        sizeQueue();
        if (host === dock) revealDesktopWorkspace();
        showFeedback(host, link);
        const request = new AbortController();
        controller = request;
        const timer = setTimeout(() => request.abort('timeout'), 18000);

        try {
            const response = await fetch(link.dataset.reviewUrl, {
                signal: request.signal, cache: 'no-store', mode: 'same-origin', redirect: 'error'
            });
            if (!response.ok || !response.headers.get('content-type')?.includes('text/html')) throw new Error('Review unavailable');
            const parsed = new DOMParser().parseFromString(await response.text(), 'text/html');
            const panel = parsed.querySelector('[data-identity-review]');
            if (!panel || panel.dataset.identityReview !== row.dataset.reviewRow) throw new Error('Unexpected review');
            if (controller !== request) return;
            const moveFocus = host.contains(document.activeElement);
            host.replaceChildren(panel);
            panel.querySelectorAll('form[data-review-form] input[name="returnUrl"]').forEach(input => {
                input.value = queueUrl;
            });
            if (moveFocus) panel.querySelector('[data-review-heading]').focus({ preventScroll: true });
            if (host === dock) revealDesktopWorkspace();
        } catch {
            if (controller === request && (!request.signal.aborted || request.signal.reason === 'timeout')) {
                showFeedback(host, link, true);
            }
        } finally {
            clearTimeout(timer);
            if (controller === request) controller = undefined;
        }
    }

    panes.classList.add('is-identity-queue-enhanced');
    panes.addEventListener('click', event => {
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const target = event.target;
        const row = target.closest('[data-review-row]');
        if (!row) return;
        const control = target.closest('a, button, input, select, textarea, label, summary, [contenteditable]');
        if (control && !control.hasAttribute('data-review-url')) return;
        const link = control || row.querySelector('[data-review-url]');
        if (!link) return;
        if (!control && !getSelection()?.isCollapsed) return;
        event.preventDefault();
        if (trigger !== link) openReview(link);
    });

    for (const host of [dock, dialog]) {
        host.addEventListener('click', event => {
            if (event.target.closest('[data-review-close]')) closeReview();
            else if (event.target.closest('[data-review-retry]') && trigger) openReview(trigger);
        });
        host.addEventListener('submit', event => {
            const form = event.target;
            if (!form.matches('[data-review-form]')) return;
            if (form.dataset.submitting || (form.dataset.reviewConfirm && !window.confirm(form.dataset.reviewConfirm))) {
                event.preventDefault();
                return;
            }
            try {
                const returnsTo = form.elements.returnUrl.value;
                const next = activeRow?.nextElementSibling ?? activeRow?.previousElementSibling;
                sessionStorage.setItem(storageKey, JSON.stringify({
                    url: returnsTo, table: list.scrollTop, document: window.scrollY,
                    row: next?.dataset.reviewRow, time: Date.now()
                }));
            } catch { /* the server still returns to the filtered queue when storage is disabled */ }
            form.dataset.submitting = 'true';
            form.setAttribute('aria-busy', 'true');
            if (event.submitter) event.submitter.disabled = true;
        });
    }

    dialog.addEventListener('cancel', event => {
        event.preventDefault();
        closeReview();
    });
    dialog.addEventListener('pointerdown', event => { backdropPointerDown = event.target === dialog; });
    dialog.addEventListener('click', event => {
        if (backdropPointerDown && event.target === dialog) closeReview();
        backdropPointerDown = false;
    });
    dock.addEventListener('keydown', event => {
        if (event.key === 'Escape' && !event.defaultPrevented) {
            event.preventDefault();
            closeReview();
        }
    });
    mobile.addEventListener('change', () => {
        const nextTrigger = activeRow && visibleTrigger(activeRow);
        closeReview(false);
        if (nextTrigger) openReview(nextTrigger);
    });

    try {
        const saved = JSON.parse(sessionStorage.getItem(storageKey));
        if (saved?.url === queueUrl) {
            sessionStorage.removeItem(storageKey);
            if (Date.now() - saved.time < 30000) requestAnimationFrame(() => {
                window.scrollTo(0, saved.document);
                list.scrollTop = saved.table;
                const row = saved.row && panes.querySelector(`[data-review-row="${CSS.escape(saved.row)}"]`);
                const focusLink = row && visibleTrigger(row);
                if (focusLink) focusLink.focus({ preventScroll: true });
            });
        }
    } catch { /* storage is optional */ }
})();
