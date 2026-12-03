/*
 * Student sign-in page cleanup.
 *
 * The portal keeps an offline snapshot in IndexedDB, HTML in Cache Storage and a few localStorage
 * keys. Signing out (or having a session expire) must never leave a previous student's data behind
 * on a shared device. This runs on every auth page load and reacts to the service worker's
 * PORTAL_SESSION_EXPIRED / PORTAL_LOGGED_OUT messages.
 *
 * Plain browser JavaScript, no dependencies, defensive against missing APIs.
 */
(function () {
    'use strict';

    var SNAPSHOT_PREFIX = 'ecert.portal.snapshot.';
    var OWNER_KEY = 'ecert.portal.owner';
    var PREWARM_KEY = 'ecert.portal.prewarmed';
    var SNAPSHOT_DB = 'ecert-portal';
    var CACHE_PREFIX = 'ecert-portal-';

    function deleteDatabase() {
        return new Promise(function (resolve) {
            try {
                if (!window.indexedDB) { resolve(); return; }
                var request = window.indexedDB.deleteDatabase(SNAPSHOT_DB);
                request.onsuccess = function () { resolve(); };
                request.onerror = function () { resolve(); };
                // An open connection in another tab blocks deletion; there is nothing else to do.
                request.onblocked = function () { resolve(); };
            } catch (e) { resolve(); }
        });
    }

    function deleteCaches() {
        try {
            if (!window.caches || !window.caches.keys) return Promise.resolve();
            return window.caches.keys().then(function (keys) {
                var targets = keys.filter(function (key) {
                    return key && key.indexOf(CACHE_PREFIX) === 0;
                });
                return Promise.all(targets.map(function (key) {
                    return window.caches.delete(key);
                }));
            }).catch(function () { /* ignore */ });
        } catch (e) { return Promise.resolve(); }
    }

    function clearStorage() {
        try {
            var storage = window.localStorage;
            if (storage) {
                var keys = [];
                for (var i = 0; i < storage.length; i++) {
                    var key = storage.key(i);
                    if (key && (key.indexOf(SNAPSHOT_PREFIX) === 0 || key === OWNER_KEY || key === PREWARM_KEY)) {
                        keys.push(key);
                    }
                }
                for (var j = 0; j < keys.length; j++) {
                    try { storage.removeItem(keys[j]); } catch (e) { /* ignore */ }
                }
            }
        } catch (e) { /* ignore */ }
        try {
            var session = window.sessionStorage;
            if (session) {
                try { session.removeItem(PREWARM_KEY); } catch (e) { /* ignore */ }
                try { session.removeItem('ecert.portal.offlineLogout'); } catch (e) { /* ignore */ }
            }
        } catch (e) { /* ignore */ }
    }

    function clearAll() {
        clearStorage();
        return Promise.all([deleteDatabase(), deleteCaches()]);
    }

    function showNotice(message) {
        try {
            var card = document.querySelector('.pt-auth__card');
            if (!card || document.querySelector('.pt-session-notice')) return;
            var notice = document.createElement('div');
            notice.className = 'pt-session-notice';
            notice.setAttribute('role', 'status');
            notice.style.cssText = 'margin:0 0 1rem;padding:.75rem 1rem;border-radius:.75rem;'
                + 'background:#fff7ed;color:#9a3412;font-size:.9rem;line-height:1.6;text-align:start';
            notice.textContent = message;
            card.insertBefore(notice, card.firstChild);
        } catch (e) { /* ignore */ }
    }

    function hasFlag(name) {
        try {
            return new RegExp('[?&]' + name + '=1').test(window.location.search || '');
        } catch (e) { return false; }
    }

    // A sign-in page is a trust boundary: drop any leftover portal data on load.
    clearAll();

    if (hasFlag('offlineLogout')) {
        showNotice('تم تسجيل الخروج من هذا الجهاز. سجّل الدخول من جديد عند توفر الاتصال.');
    } else if (hasFlag('sessionExpired')) {
        showNotice('انتهت جلستك. سجّل الدخول من جديد للمتابعة.');
    }

    try {
        if ('serviceWorker' in navigator && navigator.serviceWorker) {
            navigator.serviceWorker.addEventListener('message', function (event) {
                var data = event && event.data;
                if (!data) return;
                if (data.type === 'PORTAL_SESSION_EXPIRED') {
                    clearAll();
                    showNotice('انتهت جلستك. سجّل الدخول من جديد للمتابعة.');
                } else if (data.type === 'PORTAL_LOGGED_OUT') {
                    clearAll();
                }
            });
        }
    } catch (e) { /* ignore */ }
})();
