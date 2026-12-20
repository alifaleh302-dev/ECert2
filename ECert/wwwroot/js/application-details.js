window.initApplicationDetails = function (root, showDecision) {
    root.querySelectorAll('[data-decision-composer]').forEach(function (composer) {
        var template = composer.querySelector('[data-decision-template]');
        var templateToggle = composer.querySelector('[data-decision-template-toggle]');
        var body = composer.querySelector('[data-decision-body]');
        var send = composer.querySelector('[data-decision-send]');
        var channel = composer.querySelector('[data-decision-channel]');
        var channelToggle = composer.querySelector('[data-decision-channel-toggle]');
        var channelLabel = composer.querySelector('[data-channel-label]');
        var channelMasked = composer.querySelector('[data-channel-masked]');
        var count = composer.querySelector('[data-decision-count]');
        var canSend = composer.dataset.canSend === 'true';
        var attestation = composer.querySelector('[data-whatsapp-attestation]');
        var check = composer.querySelector('[data-whatsapp-check]');
        var state = composer.querySelector('[data-whatsapp-state]');
        function selectedChannel() {
            return channel && channel.tagName === 'SELECT' ? channel.options[channel.selectedIndex] : channel;
        }
        function needsCheck() {
            var option = selectedChannel();
            return option && option.dataset.verified === 'false';
        }

        function selectedTemplateBody() {
            if (!template) return '';
            var option = template.options[template.selectedIndex];
            return option && option.dataset.body ? option.dataset.body : '';
        }
        function updateSend() {
            if (!body || !send) return;
            var sendAllowed = canSend && body.value.trim().length > 0 && (!needsCheck() || (check && check.checked));
            send.value = sendAllowed ? 'true' : 'false';
            if (state) state.textContent = sendAllowed ? 'ستُضاف رسالتك إلى قائمة واتساب بعد حفظ القرار.' :
                'يُحفظ القرار دون إرسال الرسالة إذا لم تؤكّد الرقم.';
        }
        function updateCount() {
            if (count && body) count.textContent = body.value.length + ' / ' + body.maxLength;
        }
        function updateChannel() {
            if (!channel) return;
            var option = selectedChannel();
            if (channel.tagName === 'SELECT') {
                if (channelLabel) channelLabel.textContent = option?.dataset.label ?? '';
                if (channelMasked) channelMasked.textContent = option?.dataset.masked ?? '';
            }
            if (attestation && check) {
                attestation.classList.toggle('d-none', !needsCheck());
                check.disabled = !needsCheck();
                if (check.disabled) check.checked = false;
            }
            updateSend();
        }
        if (templateToggle && template) {
            templateToggle.addEventListener('click', function () { template.classList.toggle('d-none'); });
            template.addEventListener('change', function () {
                if (body) body.value = selectedTemplateBody();
                updateSend(); updateCount();
            });
        }
        if (channelToggle && channel) {
            channelToggle.addEventListener('click', function () { channel.classList.toggle('d-none'); });
            channel.addEventListener('change', updateChannel);
        }
        if (body) {
            body.addEventListener('input', function () { updateSend(); updateCount(); });
            if (!body.value.trim()) body.value = selectedTemplateBody();
        }
        if (check) check.addEventListener('change', updateSend);
        updateSend(); updateCount(); updateChannel();
    });

    root.querySelectorAll('[data-decision-form]').forEach(function (form) {
        form.addEventListener('submit', function () {
            var button = form.querySelector('[data-submit-button]');
            if (!button) return;
            button.disabled = true;
            button.innerHTML = '<span class="spinner-border spinner-border-sm" role="status" aria-hidden="true"></span> جارٍ التنفيذ...';
        });
    });

    root.querySelectorAll('[data-wa-review-form]').forEach(function (form) {
        var check = form.querySelector('[data-wa-check]');
        var send = form.querySelector('[data-wa-send]');
        function sync() { send.disabled = !check.checked; }
        check.addEventListener('change', sync);
        form.closest('.modal, .application-inline-confirm').addEventListener('hidden.bs.modal', function () {
            form.reset(); sync();
        });
        sync();
    });

    var state = root.querySelector('#decisionModalState');
    var openModal = state ? state.dataset.openModal : '';
    if (openModal) {
        var modal = root.querySelector('#' + CSS.escape(openModal + 'DecisionModal'));
        if (modal) showDecision(modal);
    }
};
const applicationFullDetails = document.getElementById('applicationFullDetails');
if (applicationFullDetails) {
    window.initApplicationDetails(applicationFullDetails, modal => window.bootstrap?.Modal.getOrCreateInstance(modal).show());
}
