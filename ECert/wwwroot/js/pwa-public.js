/*
 * Public + student portal PWA glue.
 * - Registers /sw.js once.
 * - Drives an install banner from beforeinstallprompt.
 * - Shows a short Arabic "add to home screen" hint on iOS Safari, where the
 *   beforeinstallprompt event does not exist.
 *
 * Everything is defensive so the script is harmless on older browsers and when
 * the optional banner markup is not present on the page.
 */
(function () {
    'use strict';

    var swRegistered = false;
    var deferredPrompt = null;
    var appInstalled = false;
    var initialized = false;

    function byId(id) {
        try { return document.getElementById(id); } catch (e) { return null; }
    }

    function isStandalone() {
        try {
            if (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches) return true;
        } catch (e) { /* ignore */ }
        try { return !!(window.navigator && window.navigator.standalone === true); } catch (e) { return false; }
    }

    function isIosSafari() {
        try {
            var nav = window.navigator || {};
            var ua = nav.userAgent || '';
            var isIos = /iPad|iPhone|iPod/.test(ua) ||
                (nav.platform === 'MacIntel' && nav.maxTouchPoints > 1);
            if (!isIos) return false;
            // Other iOS browsers cannot install to the home screen via the share sheet.
            return !/CriOS|FxiOS|EdgiOS|OPiOS|Chrome|Firefox|Edg/.test(ua);
        } catch (e) { return false; }
    }

    function hideInstallUi() {
        var banner = byId('pwaInstall');
        if (!banner) return;
        banner.hidden = true;
        banner.style.display = 'none';
    }

    function showInstallUi(hintText, showButton) {
        if (isStandalone()) { hideInstallUi(); return; }
        var banner = byId('pwaInstall');
        if (!banner) return;

        var hint = byId('pwaInstallHint');
        if (hint && hintText) hint.textContent = hintText;

        var button = byId('pwaInstallBtn');
        if (button) {
            button.hidden = !showButton;
            button.style.display = showButton ? '' : 'none';
        }

        banner.hidden = false;
        banner.style.display = '';
    }

    function registerServiceWorker() {
        try {
            if (swRegistered) return;
            if (!('serviceWorker' in navigator) || !navigator.serviceWorker) return;
            swRegistered = true;
            navigator.serviceWorker.register('/sw.js').catch(function () {
                // A failed registration (offline, unsupported context) must never break the page.
            });
        } catch (e) { /* ignore */ }
    }

    function bindInstallControls() {
        var button = byId('pwaInstallBtn');
        if (button && !button.__ecertPwaBound) {
            button.__ecertPwaBound = true;
            button.addEventListener('click', function () {
                if (!deferredPrompt) { hideInstallUi(); return; }
                try {
                    deferredPrompt.prompt();
                    var choice = deferredPrompt.userChoice;
                    if (choice && typeof choice.then === 'function') {
                        choice.then(function () {
                            deferredPrompt = null;
                            hideInstallUi();
                        }).catch(function () {
                            deferredPrompt = null;
                            hideInstallUi();
                        });
                    } else {
                        deferredPrompt = null;
                        hideInstallUi();
                    }
                } catch (e) {
                    deferredPrompt = null;
                    hideInstallUi();
                }
            });
        }

        var close = byId('pwaInstallClose');
        if (close && !close.__ecertPwaBound) {
            close.__ecertPwaBound = true;
            close.addEventListener('click', hideInstallUi);
        }
    }

    function setupInstallUi() {
        if (isStandalone()) { hideInstallUi(); return; }

        bindInstallControls();

        // iOS Safari has no beforeinstallprompt: show a manual hint instead of a button.
        if (isIosSafari() && !appInstalled) {
            showInstallUi('أضف إلى الشاشة الرئيسية: اضغط زر المشاركة ثم اختر «إضافة إلى الشاشة الرئيسية».', false);
        }
    }

    function init() {
        if (initialized) return;
        initialized = true;
        registerServiceWorker();
        setupInstallUi();
    }

    window.addEventListener('beforeinstallprompt', function (event) {
        try {
            event.preventDefault();
            deferredPrompt = event;
            appInstalled = false;
            showInstallUi('ثبّت بوابة الطالب للوصول السريع من شاشتك الرئيسية.', true);
        } catch (e) { /* ignore */ }
    });

    window.addEventListener('appinstalled', function () {
        appInstalled = true;
        deferredPrompt = null;
        hideInstallUi();
    });

    try {
        var displayQuery = window.matchMedia && window.matchMedia('(display-mode: standalone)');
        if (displayQuery && displayQuery.addEventListener) {
            displayQuery.addEventListener('change', function () {
                if (isStandalone()) hideInstallUi();
            });
        }
    } catch (e) { /* ignore */ }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    // Register as early as safely possible; registerServiceWorker is idempotent.
    try {
        if (document.readyState === 'complete') {
            registerServiceWorker();
        } else {
            window.addEventListener('load', registerServiceWorker);
        }
    } catch (e) { /* ignore */ }
})();
