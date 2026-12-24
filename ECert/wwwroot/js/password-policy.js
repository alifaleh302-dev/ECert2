(function () {
    'use strict';

    // Mirrors ECert/Services/PasswordPolicy.cs for instant feedback only; the server stays authoritative.
    var minLength = 8;
    var maxLength = 128;
    var commonPasswords = [
        'password', 'passw0rd', '12345678', '123456789', 'qwerty123', 'admin123',
        'admin1234', 'letmein123', 'welcome123', 'iloveyou', '123123123', 'password1'
    ];

    var letterPattern = /\p{L}/u;
    var lowercasePattern = /\p{Ll}/u;
    var uppercasePattern = /\p{Lu}/u;
    var digitPattern = /\p{Nd}/u;
    var alphanumericOnlyPattern = /^[\p{L}\p{Nd}]+$/u;

    var texts = {
        required: 'كلمة المرور مطلوبة.',
        short: 'كلمة المرور يجب أن تكون ' + minLength + ' أحرف على الأقل.',
        long: 'كلمة المرور طويلة جداً.',
        letterAndDigit: 'كلمة المرور يجب أن تحتوي على حرف ورقم على الأقل.',
        common: 'كلمة المرور شائعة جداً، اختر كلمة مرور أقوى.',
        confirmRequired: 'تأكيد كلمة المرور مطلوب',
        mismatch: 'كلمتا المرور غير متطابقتين',
        strength: ['', 'ضعيفة', 'متوسطة', 'قوية']
    };

    function passwordError(value) {
        if (!value) return texts.required;
        if (value.length < minLength) return texts.short;
        if (value.length > maxLength) return texts.long;
        if (!letterPattern.test(value) || !digitPattern.test(value)) return texts.letterAndDigit;
        if (commonPasswords.indexOf(value.toLowerCase()) !== -1) return texts.common;
        return '';
    }

    function strengthLevel(value) {
        if (!value) return 0;
        if (passwordError(value)) return 1;

        var score = 0;
        if (value.length >= 12) score += 1;
        if (lowercasePattern.test(value) && uppercasePattern.test(value)) score += 1;
        if (digitPattern.test(value)) score += 1;
        if (!alphanumericOnlyPattern.test(value)) score += 1;

        if (score >= 3) return 3;
        return score === 2 ? 2 : 1;
    }

    function setMessage(element, message) {
        if (element) element.textContent = message || '';
    }

    function markInvalid(input, invalid) {
        input.setAttribute('aria-invalid', invalid ? 'true' : 'false');
        input.classList.toggle('is-invalid', invalid);
    }

    function init(form) {
        var newInput = form.querySelector('[data-password-new]');
        if (!newInput) return;

        var confirmInput = form.querySelector('[data-password-confirm]');
        var newFeedback = form.querySelector('[data-password-new-feedback]');
        var confirmFeedback = form.querySelector('[data-password-confirm-feedback]');
        var strength = form.querySelector('[data-password-strength]');
        var strengthLabel = strength ? strength.querySelector('[data-password-strength-label]') : null;
        var attempted = false;

        function checkNew(showRequired) {
            var message = passwordError(newInput.value);
            if (message === texts.required && !showRequired) message = '';
            setMessage(newFeedback, message);
            markInvalid(newInput, !!message);
            return !passwordError(newInput.value);
        }

        function checkConfirm(showRequired) {
            if (!confirmInput) return true;

            var value = confirmInput.value;
            var message = '';
            if (!value) message = showRequired ? texts.confirmRequired : '';
            else if (value !== newInput.value) message = texts.mismatch;

            setMessage(confirmFeedback, message);
            markInvalid(confirmInput, !!message);
            return value === newInput.value && !!value;
        }

        function updateStrength() {
            if (!strength) return;
            var level = strengthLevel(newInput.value);
            strength.setAttribute('data-level', String(level));
            setMessage(strengthLabel, texts.strength[level]);
        }

        newInput.addEventListener('input', function () {
            checkNew(attempted);
            if (confirmInput && confirmInput.value) checkConfirm(true);
            updateStrength();
        });

        newInput.addEventListener('blur', function () {
            if (newInput.value) checkNew(true);
        });

        if (confirmInput) {
            confirmInput.addEventListener('input', function () { checkConfirm(true); });
            confirmInput.addEventListener('blur', function () {
                if (confirmInput.value || attempted) checkConfirm(true);
            });
        }

        form.addEventListener('submit', function (event) {
            attempted = true;
            var newValid = checkNew(true);
            var confirmValid = checkConfirm(true);
            updateStrength();

            if (!newValid || !confirmValid) {
                event.preventDefault();
                (newValid && confirmInput ? confirmInput : newInput).focus();
            }
        });

        updateStrength();
    }

    document.querySelectorAll('form[data-password-form]').forEach(init);
})();
