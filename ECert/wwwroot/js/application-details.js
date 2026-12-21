window.initApplicationDetails = function (root, showDecision) {
    root.querySelectorAll('[data-decision-composer]').forEach(composer => {
        const dialog = composer.querySelector('[data-decision-compose-dialog]');
        if (!dialog?.showModal) return;
        const toggle = composer.querySelector('[data-decision-switch]');
        const edit = composer.querySelector('[data-decision-edit]');
        const form = composer.closest('form');
        const status = form.querySelector('[data-decision-state]');
        const noNotice = status.textContent;
        const body = composer.querySelector('[data-decision-body]');
        const channel = composer.querySelector('[data-decision-channel]');
        const attestation = composer.querySelector('[data-whatsapp-attestation]');
        const check = composer.querySelector('[data-whatsapp-check]');
        const count = composer.querySelector('[data-decision-count]');
        const recipient = composer.querySelector('[data-notice-recipient]');
        const save = composer.querySelector('[data-decision-save]');
        const send = composer.querySelector('[data-decision-send]');
        const resultBody = composer.querySelector('[data-decision-result]');
        const resultChannel = composer.querySelector('[data-decision-result-channel]');
        const resultCheck = composer.querySelector('[data-decision-result-check]');
        let draft;
        let opener;
        let priorChoice;
        const needsCheck = () => channel.selectedOptions[0]?.dataset.verified === 'false';

        function syncEditor() {
            if (attestation) attestation.hidden = !needsCheck();
            const destination = channel.selectedOptions[0]?.dataset.destination;
            recipient.hidden = !destination;
            recipient.querySelector('bdi').textContent = destination || '';
            count.textContent = `${body.value.length} / ${body.maxLength}`;
            save.disabled = !body.value.trim() || body.value.length > body.maxLength || (needsCheck() && !check?.checked);
        }
        function syncChoice() {
            const sending = !!draft && toggle.checked;
            send.value = String(sending);
            resultBody.value = sending ? draft.body : '';
            resultChannel.value = sending ? draft.channel : '';
            resultCheck.value = String(sending && draft.check);
            edit.hidden = !sending;
            status.textContent = sending ? 'سيُرسل الإشعار المكتوب بعد تأكيد القرار.' : noNotice;
        }
        function openCompose(source, previous) {
            opener = source;
            priorChoice = previous;
            if (draft) {
                body.value = draft.body;
                channel.value = draft.channel;
                if (check) check.checked = draft.check;
            }
            syncEditor();
            if (!previous) status.textContent = 'اكتب الإشعار ثم احفظ النص.';
            dialog.showModal();
            // Focus the heading without opening the soft keyboard until the employee taps the field.
            const heading = dialog.querySelector('h2');
            heading.tabIndex = -1;
            heading.focus({ preventScroll: true });
        }
        function closeCompose(keep) {
            if (keep) {
                draft = { body: body.value.trim(), channel: channel.value, check: needsCheck() && !!check?.checked };
            } else {
                toggle.checked = priorChoice;
                if (!draft) {
                    body.value = body.defaultValue;
                    channel.selectedIndex = 0;
                    if (check) check.checked = false;
                }
            }
            dialog.close();
            syncChoice();
            opener?.focus({ preventScroll: true });
        }
        composer.querySelector('.application-notify-toggle').hidden = false;
        toggle.addEventListener('change', () => {
            if (toggle.checked && !draft) openCompose(toggle, false);
            else syncChoice();
        });
        edit.addEventListener('click', () => openCompose(edit, true));
        body.addEventListener('input', syncEditor);
        channel.addEventListener('change', () => { if (check) check.checked = false; syncEditor(); });
        check?.addEventListener('change', syncEditor);
        save.addEventListener('click', () => { if (!save.disabled) closeCompose(true); });
        dialog.querySelectorAll('[data-decision-discard]').forEach(button => button.addEventListener('click', () => closeCompose(false)));
        dialog.addEventListener('cancel', event => { event.preventDefault(); closeCompose(false); });
        dialog.addEventListener('keydown', event => { if (event.key === 'Escape') event.stopPropagation(); });
        form.addEventListener('submit', event => {
            if (dialog.open || (toggle.checked && !draft)) event.preventDefault();
        });
        form.closest('.modal, .application-inline-confirm')?.addEventListener('hidden.bs.modal', () => {
            if (dialog.open) closeCompose(false);
        });
        syncChoice();
    });

    root.querySelectorAll('[data-decision-form]').forEach(form => {
        form.addEventListener('submit', event => {
            if (event.defaultPrevented) return;
            const button = form.querySelector('[data-submit-button]');
            if (!button) return;
            button.disabled = true;
            button.innerHTML = '<span class="spinner-border spinner-border-sm" role="status" aria-hidden="true"></span> جارٍ التنفيذ...';
        });
    });

    root.querySelectorAll('[data-wa-review-form]').forEach(form => {
        const check = form.querySelector('[data-wa-check]');
        const send = form.querySelector('[data-wa-send]');
        const sync = () => { send.disabled = !check.checked; };
        check.addEventListener('change', sync);
        form.closest('.modal, .application-inline-confirm').addEventListener('hidden.bs.modal', () => {
            form.reset(); sync();
        });
        sync();
    });

    const openModal = root.querySelector('#decisionModalState')?.dataset.openModal;
    if (openModal) {
        const modal = root.querySelector('#' + CSS.escape(openModal + 'DecisionModal'));
        if (modal) showDecision(modal);
    }
};
