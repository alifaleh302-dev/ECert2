(() => {
    const menu = document.querySelector('.st-more');
    if (menu) {
        document.addEventListener('click', event => { if (menu.open && !menu.contains(event.target)) menu.open = false; });
        menu.addEventListener('keydown', event => {
            if (event.key !== 'Escape' || !menu.open) return;
            event.preventDefault(); menu.open = false; menu.querySelector('summary').focus();
        });
    }
    const tabs = [...document.querySelectorAll('[data-st-tab]')];
    const selectTab = tab => tabs.forEach(item => {
        const selected = item === tab;
        item.setAttribute('aria-selected', String(selected));
        item.tabIndex = selected ? 0 : -1;
        document.getElementById(item.getAttribute('aria-controls')).hidden = !selected;
    });
    for (const [index, tab] of tabs.entries()) {
        tab.addEventListener('click', () => selectTab(tab));
        tab.addEventListener('keydown', event => {
            const position = { ArrowLeft: (index + 1) % tabs.length, ArrowRight: (index - 1 + tabs.length) % tabs.length, Home: 0, End: tabs.length - 1 }[event.key];
            if (position === undefined) return;
            event.preventDefault(); selectTab(tabs[position]); tabs[position].focus();
        });
    }

    const dialog = document.querySelector('#stPanel');
    if (!dialog) return;
    const body = document.querySelector('#stPanelBody');
    const title = document.querySelector('#stPanelTitle');
    const sub = document.querySelector('#stPanelSub');
    const send = document.querySelector('#stSend');
    const csrf = dialog.querySelector('[name="__RequestVerificationToken"]').value;
    const closeButtons = [...dialog.querySelectorAll('[data-st-close]')];
    const rows = [...document.querySelectorAll('[data-st-select]')];
    const formatter = new Intl.NumberFormat('ar-YE');
    const master = document.querySelector('#stSelectPage');
    const bulk = document.querySelector('#stBulk');
    const count = document.querySelector('#stCount');
    const reviewButton = document.querySelector('#stReview');
    let trigger, current, sending = false, session = 0;
    const node = (tag, text, cls) => {
        const el = document.createElement(tag);
        if (text != null) el.textContent = text;
        if (cls) el.className = cls;
        return el;
    };
    const fmt = n => formatter.format(n);
    const icon = name => {
        const el = node('i', null, `bi bi-${name}`); el.setAttribute('aria-hidden', 'true'); return el;
    };
    const selected = () => rows.filter(row => row.checked);
    function reflectSelection() {
        if (!master) return;
        const n = selected().length;
        bulk.hidden = n === 0;
        master.checked = n === rows.length;
        master.indeterminate = n > 0 && n < rows.length;
        count.textContent = `المحدّدون: ${fmt(n)}`;
        for (const row of rows) row.closest('tr').toggleAttribute('data-selected', row.checked);
    }
    async function post(url, data) {
        const response = await fetch(url, {
            method: 'POST', cache: 'no-store', credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
            body: JSON.stringify(data)
        });
        if (!response.ok || !response.headers.get('content-type')?.includes('application/json')) throw new Error(String(response.status));
        return response.json();
    }
    function status(text, kind) { body.replaceChildren(node('p', text, kind)); }
    function group(label, entries) {
        if (!entries.length) return;
        const section = node('section', null, 'st-result-group');
        const list = node('ul'); section.append(node('h3', label), list);
        for (const entry of entries) {
            const item = node('li'), words = node('div');
            words.append(node('strong', entry.name));
            if (entry.eligible) {
                const info = node('small', `${entry.channel} · `);
                const mask = node('bdi', entry.mask); mask.dir = 'ltr'; info.append(mask); words.append(info);
            } else words.append(node('small', entry.reason || entry.status));
            item.append(words, icon(entry.eligible ? 'check2' : 'dash')); list.append(item);
        }
        body.append(section);
    }
    function summary(ok, skipped) {
        const box = node('div', null, 'st-review-stat');
        for (const [n, label] of [[ok, 'جاهزون للإرسال'], [skipped, 'لن يُرسل لهم']]) {
            const stat = node('div'); stat.append(node('strong', fmt(n)), node('span', label)); box.append(stat);
        }
        body.append(box);
    }
    async function open(initiator, ids, isBulk) {
        const mySession = ++session;
        trigger = initiator; current = null; send.hidden = true;
        title.textContent = isBulk ? 'مراجعة إنشاء الحسابات' : 'إدارة الحساب';
        sub.replaceChildren();
        if (isBulk) sub.textContent = `المحدّدون من هذه الصفحة: ${fmt(ids.length)}`;
        else {
            const number = node('bdi', initiator.dataset.stNumber ?? ''); number.dir = 'ltr';
            sub.append(initiator.dataset.stName || '', ' · ', number);
        }
        status('جارٍ التحقق من الأهلية…');
        dialog.showModal(); closeButtons[0].focus();
        try {
            const result = await post(dialog.dataset.reviewUrl, { studentIds: ids, bulk: isBulk });
            if (!dialog.open || mySession !== session) return;
            const ready = result.rows.filter(row => row.eligible);
            const skipped = result.rows.filter(row => !row.eligible);
            body.replaceChildren();
            const creation = result.purpose === 'Setup';
            if (isBulk) {
                summary(ready.length, skipped.length);
                group('سيصلهم رابط إعداد الحساب', ready);
                group('مستبعدون من الإرسال', skipped);
            } else if (ready.length) {
                const h = node('h3'); h.append(icon(creation ? 'person-plus' : 'key'), ` ${creation ? 'إنشاء حساب الطالب' : 'إعادة تعيين كلمة المرور'}`);
                body.append(h, node('p', 'يصل للطالب رابط خاص. بعد التحقق من وجهته يختار كلمة مروره بنفسه.'));
                const contact = node('div', ready[0].channel, 'st-channel');
                const destination = node('bdi', ready[0].mask); destination.dir = 'ltr'; contact.append(destination); body.append(contact);
            } else body.append(node('p', skipped[0]?.reason || 'الحساب غير متاح حالياً.'));
            if (ready.length) {
                const notice = node('p', null, 'st-account-note');
                notice.append(icon('lock'), ' لا تظهر كلمات المرور أو رموز التحقق للموظف.'); body.append(notice);
            }
            if (result.reviewToken && ready.length) {
                current = result.reviewToken;
                const text = isBulk ? `إرسال روابط الإعداد (${fmt(ready.length)})` : creation ? 'إرسال رابط إعداد الحساب' : 'إرسال رابط إعادة التعيين';
                send.replaceChildren(icon('send'), ` ${text}`); send.disabled = false; send.hidden = false;
            }
        } catch {
            if (dialog.open && mySession === session) status('تعذرت المراجعة. أغلق اللوحة وأعد المحاولة.', 'st-panel-error');
        }
    }
    for (const button of closeButtons) button.addEventListener('click', () => { if (!sending) dialog.close(); });
    dialog.addEventListener('cancel', event => { if (sending) event.preventDefault(); });
    dialog.addEventListener('close', () => { ++session; current = null; trigger?.focus(); });
    document.querySelectorAll('[data-st-account]').forEach(button => button.addEventListener('click', () => open(button, [Number(button.dataset.stAccount)], false)));
    if (master) {
        master.addEventListener('change', () => { for (const row of rows) row.checked = master.checked; reflectSelection(); });
        for (const row of rows) row.addEventListener('change', reflectSelection);
        document.querySelector('#stClear').addEventListener('click', () => {
            for (const row of rows) row.checked = false; reflectSelection(); master.focus();
        });
        reviewButton.addEventListener('click', () => {
            const ids = selected().map(row => Number(row.value));
            if (ids.length) open(reviewButton, ids, true);
        });
        reflectSelection();
    }
    send.addEventListener('click', async () => {
        if (!current || sending) return;
        const token = current; current = null; sending = true;
        send.disabled = true; closeButtons.forEach(button => { button.disabled = true; });
        status('جارٍ الإرسال. انتظر حتى تظهر النتيجة…');
        try {
            const result = await post(dialog.dataset.sendUrl, { reviewToken: token });
            body.replaceChildren(); group('نتيجة الإرسال', result.results);
        } catch {
            status('لم نتمكن من تأكيد نتيجة الإرسال. لا تعد الإرسال قبل التحقق.', 'st-panel-error');
        } finally {
            sending = false; send.hidden = true;
            closeButtons.forEach(button => { button.disabled = false; });
            closeButtons[1].textContent = 'إغلاق'; closeButtons[1].focus();
        }
    });
})();
