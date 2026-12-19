(() => {
    'use strict';
    const dashboard = document.querySelector('[data-auto-notifications]');
    const headers = { 'X-Notification-Panel': '1' };
    const wireEditor = root => {
        const editor = root.querySelector('[data-auto-template]');
        if (!editor) return;
        const body = editor.querySelector('[data-template-body]');
        editor.querySelectorAll('[data-token]').forEach(button => button.addEventListener('click', () => {
            body.setRangeText(button.dataset.token, body.selectionStart, body.selectionEnd, 'end');
            body.focus({ preventScroll: true });
        }));
        editor.querySelector('[data-an-reset]')?.addEventListener('submit', event => {
            if (!window.confirm('استعادة النص الافتراضي لكل قنوات هذا الحدث؟')) event.preventDefault();
        });
    };
    if (!dashboard) { wireEditor(document); return; }
    const search = dashboard.querySelector('[data-auto-search]');
    const locale = new Intl.NumberFormat('ar');
    const normalize = value => value.toLocaleLowerCase('ar').replace(/[\u0610-\u061a\u064b-\u065f\u0670]/g, '').replace(/[أإآ]/g, 'ا').trim();
    const applySearch = () => {
        const terms = normalize(search.value).split(/\s+/).filter(Boolean);
        let count = 0;
        for (const group of dashboard.querySelectorAll('[data-auto-group]')) {
            let visible = 0;
            for (const event of group.querySelectorAll('[data-auto-event]')) {
                const text = normalize(`${event.dataset.eventName} ${group.dataset.groupName}`);
                event.hidden = !terms.every(term => text.includes(term));
                if (!event.hidden) visible++;
            }
            group.hidden = visible === 0;
            count += visible;
        }
        dashboard.querySelector('[data-auto-count]').textContent = `${locale.format(count)} أحداث`;
        dashboard.querySelector('[data-auto-empty]').hidden = count !== 0;
    };
    search.addEventListener('input', applySearch);
    applySearch();
    dashboard.querySelector('[data-an-search-toggle]').addEventListener('click', event => {
        const button = event.currentTarget;
        const open = button.getAttribute('aria-expanded') !== 'true';
        button.setAttribute('aria-expanded', String(open));
        search.closest('.an-toolbar').classList.toggle('is-open', open);
        if (open) search.focus(); else { search.value = ''; applySearch(); }
    });
    dashboard.querySelectorAll('[data-an-channel]').forEach(button => button.addEventListener('click', () => {
        dashboard.querySelectorAll('[data-an-channel]').forEach(tab => tab.setAttribute('aria-pressed', String(tab === button)));
        dashboard.querySelectorAll('[data-an-route]').forEach(cell => cell.classList.toggle('is-active', cell.dataset.anRoute === button.dataset.anChannel));
    }));
    const setExpansion = (button, open) => {
        button.closest('[data-auto-event]').classList.toggle('is-expanded', open);
        button.setAttribute('aria-expanded', String(open));
        button.querySelector('.bi').className = `bi ${open ? 'bi-chevron-up' : 'bi-three-dots'}`;
    };
    dashboard.querySelectorAll('[data-an-more]').forEach(button => button.addEventListener('click', () => {
        const open = button.getAttribute('aria-expanded') !== 'true';
        dashboard.querySelectorAll('[data-an-more][aria-expanded=true]').forEach(other => setExpansion(other, false));
        setExpansion(button, open);
    }));
    const notice = dashboard.querySelector('[data-an-notice]');
    let noticeTimer;
    const announce = (message, error = false, target = notice) => {
        target.textContent = message;
        target.hidden = false;
        target.classList.toggle('is-error', error);
        if (target === notice) {
            clearTimeout(noticeTimer);
            if (!error) noticeTimer = setTimeout(() => { notice.hidden = true; }, 3400);
        }
    };
    const json = response => response.ok && response.headers.get('content-type')?.includes('application/json');
    if (typeof window.fetch === 'function') {
        dashboard.querySelectorAll('[data-an-toggle]').forEach(form => form.addEventListener('submit', async event => {
            event.preventDefault();
            const button = form.querySelector('button');
            if (button.getAttribute('aria-disabled') === 'true') return;
            button.setAttribute('aria-disabled', 'true');
            try {
                const response = await fetch(form.action, { method: 'POST', body: new FormData(form), headers });
                if (!json(response)) throw new Error();
                const { enabled } = await response.json();
                if (typeof enabled !== 'boolean') throw new Error();
                const state = form.parentElement.querySelector('[data-an-state]');
                const configured = form.parentElement.dataset.configured === 'true';
                form.elements.enabled.value = String(!enabled);
                button.setAttribute('aria-checked', String(enabled));
                state.textContent = enabled ? (configured ? 'مفعّل' : 'بانتظار الإعداد') : 'متوقف';
                state.classList.toggle('is-on', enabled);
                announce(enabled ? 'تم تفعيل القناة لهذا الحدث.' : 'تم إيقاف القناة لهذا الحدث.');
            } catch {
                announce('تعذّر تأكيد التغيير. حدّث الصفحة للتحقق من حالة القناة.', true);
            } finally { button.removeAttribute('aria-disabled'); }
        }));
    }
    const dialog = dashboard.querySelector('[data-an-dialog]');
    if (typeof dialog.showModal !== 'function' || typeof window.fetch !== 'function') return;
    const content = dialog.querySelector('[data-an-dialog-content]');
    let link, loading = false, saving = false;
    const close = () => { if (!saving) dialog.close(); };
    const connect = html => {
        const parsed = new DOMParser().parseFromString(html, 'text/html');
        const editor = parsed.querySelector('[data-auto-template]');
        if (!editor || parsed.querySelector('head title')) throw new Error();
        content.replaceChildren(document.importNode(editor, true));
        wireEditor(content);
        content.querySelector('[data-an-close]').addEventListener('click', close);
    };
    dashboard.querySelectorAll('[data-an-editor]').forEach(anchor => anchor.addEventListener('click', async event => {
        if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        if (loading || dialog.open) return;
        loading = true;
        link = anchor;
        anchor.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(anchor.href, { headers, cache: 'no-store' });
            if (!response.ok) throw new Error();
            connect(await response.text());
            dialog.showModal();
            notice.hidden = true;
            // Focus the close control so opening the sheet does not raise a mobile keyboard.
            content.querySelector('[data-an-close]').focus({ preventScroll: true });
        } catch { announce('تعذّر فتح القالب. حاول مرة أخرى.', true); }
        finally { loading = false; anchor.removeAttribute('aria-busy'); }
    }));
    dialog.addEventListener('close', () => { content.replaceChildren(); link?.focus({ preventScroll: true }); });
    dialog.addEventListener('cancel', event => { if (saving) event.preventDefault(); });
    let backdropPress = false;
    dialog.addEventListener('pointerdown', event => { backdropPress = event.target === dialog; });
    dialog.addEventListener('click', event => { if (backdropPress && event.target === dialog) close(); backdropPress = false; });
    dialog.addEventListener('submit', async event => {
        const form = event.target;
        if (!form.matches('[data-an-template-form]') || event.defaultPrevented) return;
        event.preventDefault();
        if (saving) return;
        saving = true;
        dialog.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(form.action, { method: 'POST', body: new FormData(form), headers });
            if (response.status === 422) {
                connect(await response.text());
                content.querySelector('[aria-invalid=true], .input-validation-error, [data-an-close]')?.focus();
                return;
            }
            if (!json(response)) throw new Error();
            const { message } = await response.json();
            if (typeof message !== 'string') throw new Error();
            dialog.close();
            announce(message);
        } catch {
            announce('تعذّر تأكيد الحفظ. افتح القالب مرة أخرى للتحقق.', true, content.querySelector('[data-an-panel-notice]'));
        } finally { saving = false; dialog.removeAttribute('aria-busy'); }
    });
})();
