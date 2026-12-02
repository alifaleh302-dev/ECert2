/* ECert admin PWA: service worker registration, install prompt, iOS hint,
   and the mobile bottom-nav "المزيد" shortcut that opens the existing drawer.
   Uses native DOM APIs so it works independently of the layout scripts. */
(function () {
    'use strict';

    var standaloneQuery = window.matchMedia ? window.matchMedia('(display-mode: standalone)') : null;
    var deferredPrompt = null;

    function isStandalone() {
        return !!(standaloneQuery && standaloneQuery.matches) || window.navigator.standalone === true;
    }

    function markStandalone() {
        if (isStandalone()) document.documentElement.classList.add('is-standalone');
    }

    function isIos() {
        var ua = window.navigator.userAgent || '';
        return /iPad|iPhone|iPod/.test(ua) ||
            (window.navigator.platform === 'MacIntel' && window.navigator.maxTouchPoints > 1);
    }

    function isSafariOnIos() {
        var ua = window.navigator.userAgent || '';
        return isIos() && /Safari/.test(ua) && !/CriOS|FxiOS|EdgiOS|OPiOS|Chrome/.test(ua);
    }

    markStandalone();

    /* ---------- Service worker ---------- */
    if ('serviceWorker' in navigator && !window.__ecertAdminSwRegistered) {
        window.__ecertAdminSwRegistered = true;

        var registerWorker = function () {
            try {
                navigator.serviceWorker.register('/sw.js', { scope: '/' })
                    .catch(function () { /* registration is best-effort */ });
            } catch (e) { /* service worker unavailable — ignore */ }
        };

        if (document.readyState === 'complete') {
            registerWorker();
        } else {
            window.addEventListener('load', registerWorker);
        }
    }

    /* ---------- Install prompt ---------- */
    var installBtn = document.getElementById('adminInstallApp');

    function hideInstall() {
        if (installBtn) installBtn.hidden = true;
    }

    function showInstall() {
        if (!installBtn || isStandalone()) return;
        installBtn.hidden = false;
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        // Only take over the prompt when this page actually renders the install button.
        if (!installBtn) return;
        e.preventDefault();
        deferredPrompt = e;
        showInstall();
    });

    if (installBtn) {
        installBtn.addEventListener('click', function () {
            if (!deferredPrompt) return;
            deferredPrompt.prompt();
            var choice = deferredPrompt.userChoice;
            deferredPrompt = null;
            hideInstall();
            if (choice && typeof choice.then === 'function') {
                choice.catch(function () { /* user dismissed — nothing to do */ });
            }
        });
    }

    window.addEventListener('appinstalled', function () {
        deferredPrompt = null;
        hideInstall();
        document.documentElement.classList.add('is-standalone');
    });

    if (isStandalone()) hideInstall();

    /* ---------- iOS Safari add-to-home-screen hint ---------- */
    function showIosHint() {
        if (isStandalone() || !isSafariOnIos()) return;
        if (document.getElementById('adminIosHint')) return;

        try {
            if (localStorage.getItem('ecert-admin-ios-hint-dismissed') === '1') return;
        } catch (e) { /* storage unavailable — show the hint */ }

        var hint = document.createElement('div');
        hint.id = 'adminIosHint';
        hint.className = 'admin-ios-hint';
        hint.setAttribute('role', 'status');
        hint.innerHTML =
            '<span class="admin-ios-hint__icon" aria-hidden="true"><i class="bi bi-phone"></i></span>' +
            '<span class="admin-ios-hint__text">لتثبيت تطبيق الإدارة على جهازك: اضغط زر المشاركة ' +
            '<i class="bi bi-share" aria-hidden="true"></i> ثم «إضافة إلى الشاشة الرئيسية».</span>' +
            '<button type="button" class="admin-ios-hint__close" aria-label="إغلاق التلميح">' +
            '<i class="bi bi-x-lg" aria-hidden="true"></i></button>';

        var close = hint.querySelector('.admin-ios-hint__close');
        if (close) {
            close.addEventListener('click', function () {
                if (hint.parentNode) hint.parentNode.removeChild(hint);
                try {
                    localStorage.setItem('ecert-admin-ios-hint-dismissed', '1');
                } catch (e) { /* ignore */ }
            });
        }

        document.body.appendChild(hint);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', showIosHint);
    } else {
        showIosHint();
    }

    /* ---------- Bottom nav "المزيد" -> existing drawer ---------- */
    var moreBtn = document.getElementById('adminNavMore');
    if (moreBtn) {
        var navToggleEl = document.getElementById('navToggle');

        // Keep the bottom-nav button's expanded state aligned with the drawer,
        // whichever control opened or closed it.
        if (navToggleEl && window.MutationObserver) {
            new MutationObserver(function () {
                var expanded = navToggleEl.getAttribute('aria-expanded') === 'true';
                moreBtn.setAttribute('aria-expanded', expanded ? 'true' : 'false');
            }).observe(navToggleEl, { attributes: true, attributeFilter: ['aria-expanded'] });
        }

        moreBtn.addEventListener('click', function () {
            if (navToggleEl) {
                navToggleEl.click();
                return;
            }

            var nav = document.getElementById('adminNav');
            var scrim = document.getElementById('navScrim');
            if (nav) nav.classList.add('is-open');
            if (scrim) {
                scrim.hidden = false;
                scrim.classList.add('is-visible');
            }
            document.body.classList.add('admin-nav-open');
            moreBtn.setAttribute('aria-expanded', 'true');
        });
    }
})();
