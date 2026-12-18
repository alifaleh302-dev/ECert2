(() => {
    'use strict';
    const dashboard = document.querySelector('[data-auto-notifications]');
    if (dashboard) {
        const search = dashboard.querySelector('[data-auto-search]');
        const normalize = value => value.toLocaleLowerCase('ar').replace(/[\u0610-\u061a\u064b-\u065f\u0670]/g, '').replace(/[أإآ]/g, 'ا').trim();
        search.addEventListener('input', () => {
            const terms = normalize(search.value).split(/\s+/).filter(Boolean);
            let count = 0;
            for (const group of dashboard.querySelectorAll('[data-auto-group]')) {
                let visible = 0;
                for (const event of group.querySelectorAll('[data-auto-event]')) {
                    const haystack = normalize(event.querySelector('h3').textContent + ' ' + group.querySelector('h2').textContent);
                    const match = terms.every(term => haystack.includes(term));
                    event.hidden = !match;
                    if (match) visible++;
                }
                group.hidden = visible === 0;
                count += visible;
            }
            dashboard.querySelector('[data-auto-count]').textContent = `${count} أحداث`;
            dashboard.querySelector('[data-auto-empty]').hidden = count !== 0;
        });
    }

    const template = document.querySelector('[data-auto-template]');
    if (!template) return;
    const body = template.querySelector('[data-template-body]');
    const subject = template.querySelector('[data-template-subject]');
    const previewBody = template.querySelector('[data-preview-body]');
    const previewSubject = template.querySelector('[data-preview-subject]');
    const channel = 'إشعار تلقائي';
    const title = template.querySelector('h1').textContent;
    const sample = new Map(Object.entries({ name: 'سارة أحمد', recipient: 'سارة أحمد', studentname: 'سارة أحمد',
        studentnumber: 'STU-00001', message: `مثال للنص الذي يولّده حدث «${title}».`,
        channel, type: template.querySelector('[name="EventKey"]').value, entitytype: 'Application', entityid: '123', date: new Intl.DateTimeFormat('ar').format(new Date()),
        portalurl: '/portal/login', الاسم: 'سارة أحمد', الرسالة: `مثال للنص الذي يولّده حدث «${title}».`, الرقم: 'STU-00001' }));
    const render = text => text.replace(/\{\{\s*([\p{L}\p{N}_]+)\s*\}\}/gu, (placeholder, key) => sample.get(key.toLowerCase()) ?? placeholder);
    const sync = () => {
        previewBody.textContent = render(body.value);
        previewSubject.textContent = subject ? render(subject.value.trim()) || template.dataset.defaultSubject || title : '';
        previewSubject.hidden = !subject;
    };
    template.querySelectorAll('[data-token]').forEach(button => button.addEventListener('click', () => {
        body.setRangeText(button.dataset.token, body.selectionStart, body.selectionEnd, 'end');
        body.focus();
        sync();
    }));
    body.addEventListener('input', sync);
    subject?.addEventListener('input', sync);
    sync();
})();
