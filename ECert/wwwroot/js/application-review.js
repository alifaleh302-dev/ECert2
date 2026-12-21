(() => {
    const dock = document.getElementById('applicationReviewDock');
    const sheet = document.getElementById('applicationReviewSheet');
    const workspace = document.getElementById('applicationReviewWorkspace');
    const status = document.getElementById('applicationReviewStatus');
    const page = workspace?.closest('.applications-page');
    if (!dock || !sheet?.showModal || !page || !status || !window.initApplicationDetails) return;

    const mobile = matchMedia('(max-width: 767.98px)');
    let request;
    let launcher;
    let currentId;
    let maybeBackdrop = false;
    let backFromConfirmation;
    const host = () => mobile.matches ? sheet : dock;
    const links = () => Array.from(page.querySelectorAll('[data-application-open]'));
    const firstVisibleLink = id => links().find(link => link.dataset.applicationOpen === id && link.getClientRects().length);

    function showInHost(content) {
        const target = host();
        const other = target === dock ? sheet : dock;
        target.replaceChildren(content);
        other.replaceChildren();
        if (target === sheet && !sheet.open) sheet.showModal();
        if (target !== sheet && sheet.open) sheet.close();
        dock.hidden = target !== dock;
        workspace.classList.toggle('has-application-review', target === dock);
    }

    function showStatus(isError = false) {
        const content = status.content.firstElementChild.cloneNode(true);
        if (isError) {
            content.querySelector('[data-app-status]').textContent = 'تعذّر تحميل تفاصيل الطلب.';
            content.querySelector('[data-app-error]').hidden = false;
            content.querySelector('[data-app-fallback]').href = launcher.href;
        }
        showInHost(content);
        content.querySelector('[data-app-close]').focus({ preventScroll: true });
    }

    function preparePanel(panel, decision) {
        const body = panel.querySelector('.application-review-body');
        const overview = [...body.children].filter(el => !el.classList.contains('modal') && !el.hidden);
        const variants = [...body.querySelectorAll('.modal')];
        let opened;
        let actionTrigger;
        let scrollTop = 0;
        const closeConfirmation = () => {
            if (!opened) return;
            opened.hidden = true;
            opened.dispatchEvent(new Event('hidden.bs.modal'));
            opened = undefined;
            backFromConfirmation = undefined;
            overview.forEach(el => { el.hidden = false; });
            body.scrollTop = scrollTop;
            const nextFocus = actionTrigger?.getClientRects().length ? actionTrigger : panel.querySelector('h2');
            nextFocus.focus({ preventScroll: true });
        };
        function showConfirmation(variant, trigger) {
            if (!variant || !variants.includes(variant)) return;
            if (!opened) scrollTop = body.scrollTop;
            if (opened) opened.hidden = true;
            overview.forEach(el => { el.hidden = true; });
            actionTrigger = trigger ?? panel.querySelector(`[data-app-confirm-target="${CSS.escape(variant.id)}"]`);
            opened = variant;
            variant.hidden = false;
            backFromConfirmation = closeConfirmation;
            body.scrollTop = 0;
            variant.querySelector('[data-app-confirm-heading]')?.focus({ preventScroll: true });
        }

        variants.forEach(variant => {
            variant.classList.remove('modal', 'fade');
            variant.classList.add('application-inline-confirm');
            variant.removeAttribute('aria-hidden');
            variant.hidden = true;
            variant.firstElementChild?.removeAttribute('class');
            const heading = variant.querySelector('[id="' + CSS.escape(variant.getAttribute('aria-labelledby')) + '"]');
            if (heading) {
                heading.tabIndex = -1;
                heading.dataset.appConfirmHeading = '';
            }
            body.append(variant);
        });
        panel.querySelectorAll('[data-bs-toggle="modal"]').forEach(control => {
            control.dataset.appConfirmTarget = control.dataset.bsTarget.slice(1);
            control.removeAttribute('data-bs-toggle');
            control.removeAttribute('data-bs-target');
        });
        panel.querySelectorAll('[data-bs-dismiss="modal"]').forEach(control => {
            control.removeAttribute('data-bs-dismiss');
            control.dataset.appConfirmBack = '';
        });
        panel.querySelectorAll('form[data-confirm]').forEach(form => {
            const question = form.dataset.confirm;
            form.removeAttribute('data-confirm');
            form.addEventListener('submit', event => { if (!window.confirm(question)) event.preventDefault(); });
        });
        panel.addEventListener('click', event => {
            const trigger = event.target.closest('[data-app-confirm-target]');
            if (trigger) showConfirmation(variants.find(variant => variant.id === trigger.dataset.appConfirmTarget), trigger);
            if (event.target.closest('[data-app-confirm-back]')) closeConfirmation();
        });
        showInHost(panel);
        panel.querySelector('h2').focus({ preventScroll: true });
        window.initApplicationDetails(panel, showConfirmation);
        if (decision === 'approve') showConfirmation(variants.find(variant => variant.id === 'approveDecisionModal'));
    }

    function removeUrlState() {
        const url = new URL(location.href);
        if (!url.searchParams.has('reviewId')) return;
        url.searchParams.delete('reviewId');
        history.replaceState(history.state, '', url);
    }

    function closePanel() {
        request?.abort();
        request = undefined;
        const nextFocus = launcher?.getClientRects().length ? launcher : firstVisibleLink(currentId);
        if (sheet.open) sheet.close();
        sheet.replaceChildren();
        dock.replaceChildren();
        dock.hidden = true;
        workspace.classList.remove('has-application-review');
        links().forEach(link => link.removeAttribute('aria-current'));
        launcher = undefined;
        currentId = undefined;
        backFromConfirmation = undefined;
        removeUrlState();
        (nextFocus ?? document.getElementById('pageSearch'))?.focus({ preventScroll: true });
    }

    async function openPanel(link) {
        request?.abort();
        backFromConfirmation = undefined;
        currentId = link.dataset.applicationOpen;
        launcher = link;
        links().forEach(option => option.removeAttribute('aria-current'));
        link.setAttribute('aria-current', 'true');
        showStatus();
        if (!mobile.matches && dock.getBoundingClientRect().top > innerHeight - 180) {
            dock.scrollIntoView({ block: 'nearest' });
        }
        const job = new AbortController();
        request = job;
        const timeout = setTimeout(() => job.abort('timeout'), 15000);
        try {
            const url = new URL(location.href);
            url.searchParams.set('reviewId', currentId);
            url.searchParams.set('panel', 'true');
            const response = await fetch(url, { signal: job.signal, cache: 'no-store', mode: 'same-origin', redirect: 'error' });
            if (!response.ok || !response.headers.get('Content-Type')?.includes('text/html')) throw new Error('Panel unavailable');
            const documentHtml = new DOMParser().parseFromString(await response.text(), 'text/html');
            const content = documentHtml.querySelector('[data-application-review]');
            if (content?.dataset.applicationReview !== link.dataset.applicationOpen) throw new Error('Unexpected application');
            if (request === job) preparePanel(content, link.dataset.applicationDecision);
        } catch {
            if (request === job && (!job.signal.aborted || job.signal.reason === 'timeout')) showStatus(true);
        } finally {
            clearTimeout(timeout);
            if (request === job) request = undefined;
        }
    }

    page.classList.add('application-row-review-enabled');
    page.addEventListener('click', event => {
        if (event.target.closest('[data-app-close]')) { closePanel(); return; }
        if (event.target.closest('[data-app-retry]') && launcher) { openPanel(launcher); return; }
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const control = event.target.closest('a, button, input, select, textarea, label, summary, [contenteditable]');
        if (control && !control.hasAttribute('data-application-open')) return;
        const row = event.target.closest('[data-application-row]');
        const link = control || row?.querySelector('[data-application-open]:not([data-application-decision])');
        if (!link || (!control && !getSelection()?.isCollapsed)) return;
        event.preventDefault();
        openPanel(link);
    });
    dock.addEventListener('keydown', event => {
        if (event.key === 'Escape') (backFromConfirmation ?? closePanel)();
    });
    sheet.addEventListener('cancel', event => { event.preventDefault(); (backFromConfirmation ?? closePanel)(); });
    sheet.addEventListener('pointerdown', event => { maybeBackdrop = event.target === sheet; });
    sheet.addEventListener('click', event => {
        if (event.target === sheet && maybeBackdrop) (backFromConfirmation ?? closePanel)();
        maybeBackdrop = false;
    });
    mobile.addEventListener('change', () => {
        const content = (mobile.matches ? dock : sheet).firstElementChild;
        if (!content) return;
        const focus = content.contains(document.activeElement) ? document.activeElement : content.querySelector('h2');
        showInHost(content);
        focus?.focus({ preventScroll: true });
    });
    const initial = document.getElementById('applicationReviewInitial')?.firstElementChild;
    if (initial) {
        currentId = initial.dataset.applicationReview;
        launcher = firstVisibleLink(currentId);
        launcher?.setAttribute('aria-current', 'true');
        // Use the layout's existing flash queue, but put feedback inside the active surface.
        // A mobile dialog is in the top layer, above a toast on the background page.
        const flashes = Array.isArray(window.__ecertFlash) ? window.__ecertFlash.splice(0) : [];
        for (const flash of flashes.reverse()) {
            if (typeof flash.message !== 'string') continue;
            const notice = document.createElement('div');
            const type = ['danger', 'success', 'warning', 'info'].includes(flash.type) ? flash.type : 'info';
            notice.className = `alert alert-${type} py-2 mb-0`;
            notice.setAttribute('role', type === 'danger' ? 'alert' : 'status');
            notice.textContent = flash.message;
            initial.querySelector('.identity-review-heading').after(notice);
        }
        preparePanel(initial);
    }
})();
