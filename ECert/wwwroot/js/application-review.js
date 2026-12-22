(() => {
    const dock = document.getElementById('applicationReviewDock');
    const sheet = document.getElementById('applicationReviewSheet');
    const workspace = document.getElementById('applicationReviewWorkspace');
    const status = document.getElementById('applicationReviewStatus');
    const queue = workspace?.closest('.applications-page');
    const originIndex = sheet?.dataset.applicationIndex;
    const page = originIndex ? document : queue;
    if ((!originIndex && !dock) || !sheet?.showModal || !page || !status || !window.initApplicationDetails) return;

    const mobile = matchMedia('(max-width: 767.98px)');
    let request;
    let launcher;
    let fallbackUrl;
    let requestedDecision;
    let currentId;
    let maybeBackdrop = false;
    let backFromConfirmation;
    let savingDecision = false;
    const host = () => originIndex || mobile.matches ? sheet : dock;
    const links = () => Array.from(page.querySelectorAll('[data-application-open]'));
    const firstVisibleLink = id => links().find(link => link.dataset.applicationOpen === id && link.getClientRects().length);

    function showInHost(content) {
        const target = host();
        const other = target === dock ? sheet : dock;
        target.replaceChildren(content);
        other?.replaceChildren();
        if (target === sheet && !sheet.open) sheet.showModal();
        if (target !== sheet && sheet.open) sheet.close();
        if (dock) dock.hidden = target !== dock;
        workspace?.classList.toggle('has-application-review', target === dock);
    }

    function showStatus(isError = false) {
        const content = status.content.firstElementChild.cloneNode(true);
        if (isError) {
            content.querySelector('[data-app-status]').textContent = 'تعذّر تحميل تفاصيل الطلب.';
            content.querySelector('[data-app-error]').hidden = false;
            content.querySelector('[data-app-fallback]').href = fallbackUrl;
        }
        showInHost(content);
        content.querySelector('[data-app-close]').focus({ preventScroll: true });
    }

    async function saveOriginDecision(event) {
        const form = event.target;
        if (!form.matches('form[data-decision-form]') || event.defaultPrevented) return;
        event.preventDefault();
        if (savingDecision) return;
        const id = currentId;
        const data = new FormData(form);
        savingDecision = true;
        const panel = form.closest('[data-application-review]');
        const buttons = Array.from(panel.querySelectorAll('[data-app-close], [data-app-confirm-back]'));
        buttons.forEach(button => { button.disabled = true; });
        const timeout = new AbortController();
        const timer = setTimeout(() => timeout.abort(), 45000);
        let saved;
        try {
            const response = await fetch(form.action, {
                method: 'POST', body: data, mode: 'same-origin', redirect: 'error', cache: 'no-store',
                headers: { 'X-Application-Decision-Panel': '1' }, signal: timeout.signal
            });
            const contentType = response.headers.get('Content-Type') ?? '';
            if (!response.ok) throw new Error('Decision result unavailable');
            if (contentType.includes('application/json')) {
                const result = await response.json();
                if (String(result.applicationId) !== id || typeof result.stageLabel !== 'string' ||
                    ![result.success, result.warning, result.error].every(message => message == null || typeof message === 'string') ||
                    !(result.success || result.warning || result.error)) throw new Error('Unexpected decision result');
                saved = result;
            } else if (contentType.includes('text/html')) {
                const result = new DOMParser().parseFromString(await response.text(), 'text/html')
                    .querySelector('[data-application-review]');
                if (result?.dataset.applicationReview !== id || !result.querySelector('[data-app-decision-result]')) {
                    throw new Error('Unexpected decision error');
                }
                preparePanel(result);
            } else {
                throw new Error('Unexpected decision response');
            }
        } catch {
            // The write may have landed. Offer a fresh GET, never retry the POST automatically.
            showStatus(true);
            host().querySelector('[data-app-status]').textContent = 'تعذّر التحقق من نتيجة الحفظ. حدّث تفاصيل الطلب قبل محاولة الحفظ مرة أخرى.';
            host().querySelector('[data-app-retry]').textContent = 'تحديث تفاصيل الطلب';
            backFromConfirmation = undefined;
        } finally {
            clearTimeout(timer);
            savingDecision = false;
            buttons.forEach(button => { button.disabled = false; });
        }
        if (!saved) return;

        const originStage = document.querySelector(`[data-application-stage-for="${CSS.escape(id)}"]`);
        if (originStage) originStage.textContent = saved.stageLabel;
        // A native modal sits above even fixed-position toasts until it leaves the top layer.
        closePanel();
        if (saved.success) Notify.success(saved.success);
        if (saved.warning) Notify.warning(saved.warning);
        if (saved.error) Notify.error(saved.error);
    }

    function preparePanel(panel, decision) {
        backFromConfirmation = undefined;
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
        if (originIndex) panel.addEventListener('submit', saveOriginDecision);
        if (decision === 'approve') showConfirmation(variants.find(variant => variant.id === 'approveDecisionModal'));
    }

    function syncReviewUrl(id) {
        if (originIndex) return;
        const url = new URL(location.href);
        if (id == null) {
            if (!url.searchParams.has('reviewId')) return;
            url.searchParams.delete('reviewId');
        } else {
            if (url.searchParams.get('reviewId') === id) return;
            url.searchParams.set('reviewId', id);
        }
        history.replaceState(history.state, '', url);
    }

    function closePanel() {
        if (savingDecision) return;
        request?.abort();
        request = undefined;
        const nextFocus = launcher?.getClientRects().length ? launcher : firstVisibleLink(currentId);
        if (sheet.open) sheet.close();
        sheet.replaceChildren();
        dock?.replaceChildren();
        if (dock) dock.hidden = true;
        workspace?.classList.remove('has-application-review');
        links().forEach(link => link.removeAttribute('aria-current'));
        launcher = undefined;
        fallbackUrl = undefined;
        requestedDecision = undefined;
        currentId = undefined;
        backFromConfirmation = undefined;
        syncReviewUrl();
        (nextFocus ?? document.getElementById('pageSearch'))?.focus({ preventScroll: true });
    }

    async function openPanel(id, url, source, decision) {
        request?.abort();
        backFromConfirmation = undefined;
        currentId = id;
        launcher = source;
        fallbackUrl = url.href;
        requestedDecision = decision;
        links().forEach(option => option.removeAttribute('aria-current'));
        if (launcher?.matches('[data-application-open]')) launcher.setAttribute('aria-current', 'true');
        showStatus();
        if (dock && !mobile.matches && dock.getBoundingClientRect().top > innerHeight - 180) {
            dock.scrollIntoView({ block: 'nearest' });
        }
        const job = new AbortController();
        request = job;
        const timeout = setTimeout(() => job.abort('timeout'), 15000);
        try {
            const panelUrl = new URL(originIndex ? url.href : location.href);
            panelUrl.searchParams.set('reviewId', currentId);
            panelUrl.searchParams.set('panel', 'true');
            const response = await fetch(panelUrl, { signal: job.signal, cache: 'no-store', mode: 'same-origin', redirect: 'error' });
            if (!response.ok || !response.headers.get('Content-Type')?.includes('text/html')) throw new Error('Panel unavailable');
            const documentHtml = new DOMParser().parseFromString(await response.text(), 'text/html');
            const content = documentHtml.querySelector('[data-application-review]');
            if (content?.dataset.applicationReview !== id) throw new Error('Unexpected application');
            if (request === job) {
                preparePanel(content, decision);
                syncReviewUrl(id);
            }
        } catch {
            if (request === job && (!job.signal.aborted || job.signal.reason === 'timeout')) showStatus(true);
        } finally {
            clearTimeout(timeout);
            if (request === job) request = undefined;
        }
    }

    // Only existing, same-origin Applications links may open the originating-page overlay.
    function openFromOrigin(href, source, expectedId) {
        if (!originIndex || !href) return false;
        if (savingDecision) return true;
        let url;
        try { url = new URL(href, location.href); } catch { return false; }
        const index = new URL(originIndex, location.href);
        const id = url.searchParams.get('reviewId');
        if (url.origin !== index.origin || url.pathname !== index.pathname || !id ||
            !/^[1-9]\d*$/.test(id) || (expectedId && id !== expectedId)) return false;
        openPanel(id, url, source);
        return true;
    }

    queue?.classList.add('application-row-review-enabled');
    if (originIndex) window.openOriginApplicationReview = openFromOrigin;
    const closeOrRetry = event => {
        if (event.target.closest('[data-app-close]')) { closePanel(); return true; }
        if (event.target.closest('[data-app-retry]') && fallbackUrl) {
            openPanel(currentId, new URL(fallbackUrl), launcher, requestedDecision);
            return true;
        }
        return false;
    };
    if (originIndex) sheet.addEventListener('click', closeOrRetry);
    page.addEventListener('click', event => {
        if (!originIndex && closeOrRetry(event)) return;
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const control = event.target.closest('a, button, input, select, textarea, label, summary, [contenteditable]');
        if (control && !control.hasAttribute('data-application-open')) return;
        if (originIndex) {
            if (control?.matches('a:not([download]):not([target])') &&
                openFromOrigin(control.href, control, control.dataset.applicationOpen)) event.preventDefault();
            return;
        }
        const row = event.target.closest('[data-application-row]');
        const link = control || row?.querySelector('[data-application-open]:not([data-application-decision])');
        if (!link || (!control && !getSelection()?.isCollapsed)) return;
        event.preventDefault();
        openPanel(link.dataset.applicationOpen, new URL(link.href), link, link.dataset.applicationDecision);
    });
    dock?.addEventListener('keydown', event => {
        if (event.key === 'Escape') (backFromConfirmation ?? closePanel)();
    });
    sheet.addEventListener('cancel', event => {
        event.preventDefault();
        if (!savingDecision) (backFromConfirmation ?? closePanel)();
    });
    sheet.addEventListener('pointerdown', event => { maybeBackdrop = event.target === sheet; });
    sheet.addEventListener('click', event => {
        if (!savingDecision && event.target === sheet && maybeBackdrop) (backFromConfirmation ?? closePanel)();
        maybeBackdrop = false;
    });
    mobile.addEventListener('change', () => {
        if (originIndex) return;
        const content = (mobile.matches ? dock : sheet).firstElementChild;
        if (!content) return;
        const focus = content.contains(document.activeElement) ? document.activeElement : content.querySelector('h2');
        showInHost(content);
        focus?.focus({ preventScroll: true });
    });
    const initial = document.getElementById('applicationReviewInitial')?.firstElementChild;
    if (!originIndex && initial) {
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
