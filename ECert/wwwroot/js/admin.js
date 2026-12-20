/* ECert admin shell behaviours: theme, collapsible nav, user menu, mobile drawer. */
(function () {
    'use strict';

    var THEME_KEY = 'ecert-admin-theme';
    var root = document.documentElement;

    /* ---------- Theme ---------- */
    function syncThemeIcon() {
        var btn = document.getElementById('themeToggle');
        if (!btn) return;
        var dark = root.getAttribute('data-theme') === 'dark';
        btn.innerHTML = '<i class="bi ' + (dark ? 'bi-sun' : 'bi-moon-stars') + '" aria-hidden="true"></i>';
        btn.setAttribute('aria-pressed', dark ? 'true' : 'false');
    }

    var themeToggle = document.getElementById('themeToggle');
    if (themeToggle) {
        syncThemeIcon();
        themeToggle.addEventListener('click', function () {
            var next = root.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
            root.setAttribute('data-theme', next);
            try { localStorage.setItem(THEME_KEY, next); } catch (e) { /* ignore */ }
            syncThemeIcon();
        });
    }

    /* ---------- Optional desktop navigation rail ---------- */
    var railSwitch = document.getElementById('navRailSwitch');
    var railMedia = window.matchMedia('(min-width: 1101px)');
    var railNav = document.getElementById('adminNav');
    if (railSwitch && railNav) {
        var tip = document.createElement('span');
        tip.className = 'admin-nav__rail-tip';
        tip.hidden = true;
        tip.setAttribute('aria-hidden', 'true');
        document.body.appendChild(tip);
        var tipAnchor = null;
        var hideTip = function () { tip.hidden = true; tipAnchor = null; };
        var isRail = function () { return root.getAttribute('data-nav-rail') === 'true'; };
        var reflectRail = function () {
            railSwitch.setAttribute('aria-pressed', String(isRail()));
            railSwitch.title = isRail() ? 'توسيع الشريط الجانبي' : 'طي الشريط الجانبي';
        };
        var showTip = function (event) {
            if (!railMedia.matches || !isRail()) return;
            var control = event.target.closest('.admin-nav__link, .admin-nav__toggle');
            if (!control || control === tipAnchor) return;
            var label = control.querySelector('.admin-nav__label');
            if (!label) return;
            var bounds = control.getBoundingClientRect();
            tip.textContent = label.textContent;
            tip.style.left = (bounds.right + 8) + 'px';
            tip.style.top = Math.max(20, Math.min(window.innerHeight - 20, bounds.top + bounds.height / 2)) + 'px';
            tip.hidden = false;
            tipAnchor = control;
        };
        railSwitch.addEventListener('click', function () {
            var next = !isRail();
            root.setAttribute('data-nav-rail', String(next));
            try { localStorage.setItem('ecert-admin-nav-rail', String(next)); } catch (e) { /* private browsing */ }
            hideTip();
            reflectRail();
        });
        railNav.addEventListener('pointerover', showTip);
        railNav.addEventListener('pointerout', function (event) {
            if (tipAnchor && !tipAnchor.contains(event.relatedTarget)) hideTip();
        });
        railNav.addEventListener('focusin', showTip);
        railNav.addEventListener('focusout', hideTip);
        railNav.addEventListener('scroll', hideTip, true);
        railMedia.addEventListener('change', hideTip);
        document.addEventListener('keydown', function (event) { if (event.key === 'Escape') hideTip(); });
        reflectRail();
    }

    /* ---------- Collapsible nav groups ---------- */
    var toggles = Array.prototype.slice.call(document.querySelectorAll('.admin-nav__toggle'));
    toggles.forEach(function (toggle) {
        var panel = document.getElementById(toggle.getAttribute('aria-controls'));
        if (!panel) return;

        toggle.addEventListener('click', function () {
            var open = toggle.getAttribute('aria-expanded') === 'true';
            toggle.setAttribute('aria-expanded', open ? 'false' : 'true');
            panel.classList.toggle('is-open', !open);
            panel.inert = open;
        });

        // Persist the collapsed/expanded choice per group.
        try {
            var stored = localStorage.getItem('ecert-nav-' + toggle.dataset.navGroup);
            if (stored === 'open' && toggle.getAttribute('aria-expanded') !== 'true') {
                toggle.setAttribute('aria-expanded', 'true');
                panel.classList.add('is-open');
            } else if (stored === 'closed') {
                toggle.setAttribute('aria-expanded', 'false');
                panel.classList.remove('is-open');
            }
        } catch (e) { /* ignore */ }

        panel.inert = toggle.getAttribute('aria-expanded') !== 'true';
        toggle.addEventListener('click', function () {
            try {
                localStorage.setItem('ecert-nav-' + toggle.dataset.navGroup,
                    toggle.getAttribute('aria-expanded') === 'true' ? 'open' : 'closed');
            } catch (e) { /* ignore */ }
        });
    });

    /* ---------- User menu ---------- */
    var trigger = document.getElementById('userMenuTrigger');
    var panel = document.getElementById('userMenuPanel');
    if (trigger && panel) {
        trigger.addEventListener('click', function (e) {
            e.stopPropagation();
            var open = panel.classList.toggle('is-open');
            trigger.setAttribute('aria-expanded', open ? 'true' : 'false');
        });

        document.addEventListener('click', function (e) {
            if (!panel.classList.contains('is-open')) return;
            if (!panel.contains(e.target) && !trigger.contains(e.target)) {
                panel.classList.remove('is-open');
                trigger.setAttribute('aria-expanded', 'false');
            }
        });
    }

    /* ---------- Mobile drawer ---------- */
    var nav = document.getElementById('adminNav');
    var navToggle = document.getElementById('navToggle');
    var navClose = document.getElementById('navClose');
    var scrim = document.getElementById('navScrim');
    var drawerOpener = null;

    function openNav() {
        if (!nav || nav.classList.contains('is-open')) return;
        drawerOpener = document.activeElement instanceof HTMLElement && document.activeElement !== document.body
            ? document.activeElement : navToggle;
        nav.classList.add('is-open');
        if (scrim) { scrim.hidden = false; requestAnimationFrame(function () { scrim.classList.add('is-visible'); }); }
        if (navToggle) navToggle.setAttribute('aria-expanded', 'true');
        document.body.classList.add('admin-nav-open');
        var focusOnOpen = function () {
            if (!navClose || !nav.classList.contains('is-open')) return;
            if (getComputedStyle(navClose).visibility !== 'visible') {
                requestAnimationFrame(focusOnOpen);
                return;
            }
            navClose.focus({ preventScroll: true });
        };
        requestAnimationFrame(focusOnOpen);
    }

    function closeNav(restoreFocus) {
        if (!nav || !nav.classList.contains('is-open')) return;
        nav.classList.remove('is-open');
        if (scrim) { scrim.classList.remove('is-visible'); scrim.hidden = true; }
        if (navToggle) navToggle.setAttribute('aria-expanded', 'false');
        document.body.classList.remove('admin-nav-open');
        if (restoreFocus) drawerOpener?.focus({ preventScroll: true });
        drawerOpener = null;
    }

    if (navToggle) navToggle.addEventListener('click', openNav);
    if (navClose) navClose.addEventListener('click', function () { closeNav(true); });
    if (scrim) scrim.addEventListener('click', function () { closeNav(true); });

    // Navigating from the drawer should not leave it covering the destination page.
    if (nav) {
        nav.addEventListener('click', function (e) {
            var link = e.target.closest('a[href]');
            if (link && window.innerWidth <= 1100) closeNav();
        });
        nav.addEventListener('keydown', function (event) {
            if (event.key !== 'Tab' || !nav.classList.contains('is-open')) return;
            var controls = Array.from(nav.querySelectorAll('button, a[href]')).filter(function (control) {
                return !control.disabled && !control.closest('[inert]') && control.getClientRects().length > 0;
            });
            var first = controls[0];
            var last = controls[controls.length - 1];
            if (event.shiftKey && event.target === first) { event.preventDefault(); last.focus(); }
            if (!event.shiftKey && event.target === last) { event.preventDefault(); first.focus(); }
        });
    }

    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape') return;
        if (nav && nav.classList.contains('is-open')) closeNav(true);
        if (panel && panel.classList.contains('is-open')) {
            panel.classList.remove('is-open');
            if (trigger) trigger.setAttribute('aria-expanded', 'false');
        }
    });

    window.addEventListener('resize', function () {
        if (window.innerWidth > 1100) closeNav();
    });
})();
