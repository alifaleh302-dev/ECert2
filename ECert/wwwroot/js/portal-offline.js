/*
 * Student portal offline glue.
 * - Detects connectivity and drives the offline banner/toast.
 * - Keeps a local JSON snapshot plus cached portal pages for offline rendering.
 * - Blocks server-only actions while offline with an Arabic message.
 * - Cleans cached student data on logout or account switch.
 * - Provides client-side Arabic-aware filtering/sorting for portal lists.
 *
 * Plain browser JavaScript, no dependencies, defensive against missing markup.
 */
(function () {
    'use strict';

    var PORTAL_CACHE = 'ecert-portal-v2';
    var SNAPSHOT_PREFIX = 'ecert.portal.snapshot.';
    var SNAPSHOT_DB = 'ecert-portal';
    var SNAPSHOT_STORE = 'snapshots';
    var SNAPSHOT_DB_VERSION = 1;
    var SNAPSHOT_MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000;
    var OWNER_KEY = 'ecert.portal.owner';
    var PREWARM_KEY = 'ecert.portal.prewarmed';
    var OFFLINE_LOGOUT_FLAG = 'ecert.portal.offlineLogout';
    var PREWARM_PAGES = [
        '/portal',
        '/portal/courses',
        '/portal/events',
        '/portal/notifications',
        '/portal/certificates',
        '/portal/payments'
    ];
    var AUTH_PATHS = [
        '/portal/login',
    '/portal/signup',
            '/portal/verify',
        '/portal/forgot-password',
        '/portal/set-password',
        '/portal/reset-password',
        '/portal/logout'
    ];
    var OFFLINE_BANNER_MESSAGE = 'أنت غير متصل بالإنترنت — تُعرض بيانات محفوظة محليًا.';
    var OFFLINE_ACTION_MESSAGE = 'يتطلب هذا الإجراء اتصالاً بالإنترنت لإتمامه. تحقق من الاتصال ثم حاول مرة أخرى.';

    var toastTimer = null;

    function byId(id) {
        try { return document.getElementById(id); } catch (e) { return null; }
    }

    function getStorage() {
        try { return window.localStorage; } catch (e) { return null; }
    }

    function getSession() {
        try { return window.sessionStorage; } catch (e) { return null; }
    }

    function storageGet(key) {
        var storage = getStorage();
        if (!storage) return null;
        try { return storage.getItem(key); } catch (e) { return null; }
    }

    function storageSet(key, value) {
        var storage = getStorage();
        if (!storage) return false;
        try { storage.setItem(key, value); return true; } catch (e) { return false; }
    }

    function sessionGet(key) {
        var storage = getSession();
        if (!storage) return null;
        try { return storage.getItem(key); } catch (e) { return null; }
    }

    function sessionSet(key, value) {
        var storage = getSession();
        if (!storage) return false;
        try { storage.setItem(key, value); return true; } catch (e) { return false; }
    }

    function sessionRemove(key) {
        var storage = getSession();
        if (!storage) return;
        try { storage.removeItem(key); } catch (e) { /* ignore */ }
    }

    function isOnline() {
        try {
            return !(window.navigator && window.navigator.onLine === false);
        } catch (e) {
            return true;
        }
    }

    function getStudentId() {
        try {
            var body = document.body;
            if (body && body.getAttribute) {
                var value = body.getAttribute('data-student-id');
                if (value) return String(value).replace(/^\s+|\s+$/g, '');
            }
        } catch (e) { /* ignore */ }
        return '';
    }

    var snapshotMemory = null;

    function snapshotKey(studentId) {
        return SNAPSHOT_PREFIX + studentId;
    }

    function openSnapshotDb() {
        return new Promise(function (resolve, reject) {
            if (!window.indexedDB) {
                reject(new Error('indexeddb-unavailable'));
                return;
            }
            var request = window.indexedDB.open(SNAPSHOT_DB, SNAPSHOT_DB_VERSION);
            request.onupgradeneeded = function () {
                var db = request.result;
                if (!db.objectStoreNames.contains(SNAPSHOT_STORE)) {
                    db.createObjectStore(SNAPSHOT_STORE, { keyPath: 'studentId' });
                }
            };
            request.onsuccess = function () { resolve(request.result); };
            request.onerror = function () { reject(request.error || new Error('indexeddb-open-failed')); };
        });
    }

    function idbGet(studentId) {
        return openSnapshotDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(SNAPSHOT_STORE, 'readonly');
                var request = tx.objectStore(SNAPSHOT_STORE).get(studentId);
                request.onsuccess = function () { closeDb(db); resolve(request.result || null); };
                request.onerror = function () { closeDb(db); reject(request.error); };
            });
        });
    }

    function idbPut(record) {
        return openSnapshotDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(SNAPSHOT_STORE, 'readwrite');
                tx.objectStore(SNAPSHOT_STORE).put(record);
                tx.oncomplete = function () { closeDb(db); resolve(true); };
                tx.onerror = function () { closeDb(db); reject(tx.error); };
            });
        });
    }

    function idbDelete(studentId) {
        return openSnapshotDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(SNAPSHOT_STORE, 'readwrite');
                tx.objectStore(SNAPSHOT_STORE).delete(studentId);
                tx.oncomplete = function () { closeDb(db); resolve(true); };
                tx.onerror = function () { closeDb(db); reject(tx.error); };
            });
        });
    }

    function idbClear() {
        return openSnapshotDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(SNAPSHOT_STORE, 'readwrite');
                tx.objectStore(SNAPSHOT_STORE).clear();
                tx.oncomplete = function () { closeDb(db); resolve(true); };
                tx.onerror = function () { closeDb(db); reject(tx.error); };
            });
        });
    }

    // Closing every connection is what lets the page (or the service worker) delete the database.
    function closeDb(db) {
        try { if (db && db.close) db.close(); } catch (e) { /* ignore */ }
    }

    function readLegacySnapshot(studentId) {
        var raw = storageGet(snapshotKey(studentId));
        if (!raw) return null;
        try {
            var parsed = JSON.parse(raw);
            if (parsed && typeof parsed === 'object' && parsed.savedAt) {
                parsed.studentId = studentId;
                return parsed;
            }
        } catch (e) { /* ignore malformed legacy snapshot */ }
        return null;
    }

    function removeLegacySnapshot(studentId) {
        var storage = getStorage();
        if (!storage) return;
        try { storage.removeItem(snapshotKey(studentId)); } catch (e) { /* ignore */ }
    }

    function isSnapshotFresh(record) {
        if (!record || !record.savedAt) return false;
        var savedAt = Date.parse(record.savedAt);
        if (isNaN(savedAt)) return false;
        return (Date.now() - savedAt) <= SNAPSHOT_MAX_AGE_MS;
    }

    function readSnapshot(studentId) {
        if (!studentId) return null;
        if (snapshotMemory && snapshotMemory.studentId === studentId) {
            if (isSnapshotFresh(snapshotMemory)) return snapshotMemory;
            snapshotMemory = null;
            try { idbDelete(studentId).catch(function () { /* ignore */ }); } catch (e) { /* ignore */ }
        }
        var legacy = readLegacySnapshot(studentId);
        if (legacy && !isSnapshotFresh(legacy)) {
            removeLegacySnapshot(studentId);
            return null;
        }
        return legacy;
    }

    function writeSnapshot(studentId, record) {
        record.studentId = studentId;
        snapshotMemory = record;
        return idbPut(record)
            .then(function () { removeLegacySnapshot(studentId); return record; })
            .catch(function () {
                // Older browsers without IndexedDB still get a usable snapshot.
                storageSet(snapshotKey(studentId), JSON.stringify(record));
                return record;
            });
    }

    function hydrateSnapshot() {
        var studentId = getStudentId();
        if (!studentId) return Promise.resolve(null);
        var legacy = readLegacySnapshot(studentId);
        if (legacy && !isSnapshotFresh(legacy)) {
            removeLegacySnapshot(studentId);
            legacy = null;
        }
        return idbGet(studentId)
            .then(function (record) {
                if (record && !isSnapshotFresh(record)) {
                    try { idbDelete(studentId).catch(function () { /* ignore */ }); } catch (e) { /* ignore */ }
                    record = null;
                }
                if (record) {
                    snapshotMemory = record;
                    removeLegacySnapshot(studentId);
                    return record;
                }
                if (legacy) {
                    snapshotMemory = legacy;
                    return idbPut(legacy).then(function () {
                        removeLegacySnapshot(studentId);
                        return legacy;
                    });
                }
                return null;
            })
            .catch(function () {
                if (legacy && isSnapshotFresh(legacy)) snapshotMemory = legacy;
                return snapshotMemory;
            })
            .then(function (record) {
                updateSyncStamp();
                return record;
            });
    }

    function formatSavedAt(iso) {
        try {
            var date = new Date(iso);
            if (!date || isNaN(date.getTime())) return '';
            try { return date.toLocaleString('ar', { dateStyle: 'short', timeStyle: 'short' }); } catch (e) { /* ignore */ }
            try { return date.toLocaleString('ar'); } catch (e) { /* ignore */ }
            return date.toLocaleString();
        } catch (e) {
            return '';
        }
    }

    function updateSyncStamp() {
        var element = byId('portalSyncStamp');
        if (!element) return;
        var snapshot = readSnapshot(getStudentId());
        if (!snapshot || !snapshot.savedAt) {
            element.textContent = '';
            return;
        }
        var formatted = formatSavedAt(snapshot.savedAt);
        element.textContent = formatted ? ('آخر مزامنة: ' + formatted) : '';
    }

    function showToast(message, duration) {
        var toast = byId('portalOfflineToast');
        if (!toast) return;
        toast.textContent = message;
        toast.hidden = false;
        if (toast.style) toast.style.display = '';
        if (toast.classList && toast.classList.add) toast.classList.add('is-visible');
        if (toastTimer) {
            try { clearTimeout(toastTimer); } catch (e) { /* ignore */ }
        }
        toastTimer = setTimeout(function () {
            toast.hidden = true;
            if (toast.style) toast.style.display = 'none';
            if (toast.classList && toast.classList.remove) toast.classList.remove('is-visible');
            toastTimer = null;
        }, duration || 5000);
    }

    function showOfflineMessage(message) {
        showToast(message || OFFLINE_ACTION_MESSAGE, 6000);
    }

    function setBanner(offline) {
        var banner = byId('portalOfflineBanner');
        if (banner) {
            banner.hidden = !offline;
            if (banner.style) banner.style.display = offline ? '' : 'none';
        }
        var text = byId('portalOfflineText');
        if (text && offline) text.textContent = OFFLINE_BANNER_MESSAGE;
        try {
            if (document.body && document.body.classList) {
                document.body.classList.toggle('is-offline', offline);
            }
        } catch (e) { /* ignore */ }
        if (offline) updateSyncStamp();
    }

    function applyConnectivity() {
        setBanner(!isOnline());
    }

    function applyStandaloneClass() {
        try {
            var standalone = false;
            try { standalone = !!(window.matchMedia && window.matchMedia('(display-mode: standalone)').matches); } catch (e) { /* ignore */ }
            if (!standalone) {
                try { standalone = !!(window.navigator && window.navigator.standalone === true); } catch (e) { /* ignore */ }
            }
            if (standalone && document.documentElement && document.documentElement.classList) {
                document.documentElement.classList.add('is-standalone');
            }
        } catch (e) { /* ignore */ }
    }

    function deletePortalCaches() {
        try {
            if (!window.caches || !window.caches.keys) return Promise.resolve();
            return window.caches.keys().then(function (keys) {
                var targets = keys.filter(function (key) {
                    return key && key.indexOf('ecert-portal-') === 0;
                });
                return Promise.all(targets.map(function (key) {
                    return window.caches.delete(key);
                }));
            }).catch(function () { /* ignore */ });
        } catch (e) { return Promise.resolve(); }
    }

    function clearPortalLocalData(removeOwner) {
        if (removeOwner) sessionRemove(PREWARM_KEY);
        snapshotMemory = null;
        var indexedDb = Promise.resolve();
        try {
            if (window.indexedDB) indexedDb = idbClear().catch(function () { /* ignore */ });
        } catch (e) { /* ignore */ }
        try {
            var storage = getStorage();
            if (storage) {
                var keys = [];
                for (var i = 0; i < storage.length; i++) {
                    var key = storage.key(i);
                    if (key && key.indexOf(SNAPSHOT_PREFIX) === 0) keys.push(key);
                }
                for (var j = 0; j < keys.length; j++) {
                    try { storage.removeItem(keys[j]); } catch (e) { /* ignore */ }
                }
                if (removeOwner) {
                    try { storage.removeItem(OWNER_KEY); } catch (e) { /* ignore */ }
                    var session = getSession();
                    if (session) {
                        try { session.removeItem(PREWARM_KEY); } catch (e) { /* ignore */ }
                    }
                }
            }
        } catch (e) { /* ignore */ }
        return indexedDb;
    }

    function enforceAccountIsolation() {
        var current = getStudentId();
        if (!current) return;
        var stored = storageGet(OWNER_KEY);
        if (stored && stored !== current) {
            clearPortalLocalData(true);
            deletePortalCaches();
        }
        storageSet(OWNER_KEY, current);
    }

    function refreshSnapshot() {
        if (!isOnline()) {
            updateSyncStamp();
            return Promise.resolve(null);
        }
        var studentId = getStudentId();
        if (!studentId) return Promise.resolve(null);
        try {
            return fetch('/api/portal/offline-snapshot', {
                credentials: 'same-origin',
                headers: { 'Accept': 'application/json' },
                cache: 'no-store'
            }).then(function (response) {
                if (!response || !response.ok) return null;
                return response.json().then(function (json) {
                    if (!json || !json.success) return null;
                    var record = {
                        studentId: studentId,
                        savedAt: new Date().toISOString(),
                        data: json.data
                    };
                    return writeSnapshot(studentId, record).then(function () {
                        updateSyncStamp();
                        prewarmCoursePages(record);
                        return record;
                    });
                });
            }).catch(function () { return null; });
        } catch (e) {
            return Promise.resolve(null);
        }
    }

    function isPortalPath(pathname) {
        if (!pathname) return false;
        if (pathname !== '/portal' && pathname.indexOf('/portal/') !== 0) return false;
        for (var i = 0; i < AUTH_PATHS.length; i++) {
            var authPath = AUTH_PATHS[i];
            if (pathname === authPath || pathname.indexOf(authPath + '/') === 0) return false;
        }
        return true;
    }

    function cachePortalPage(cache, path) {
        try {
            fetch(path, {
                credentials: 'same-origin',
                headers: { 'Accept': 'text/html' },
                cache: 'no-store'
            }).then(function (response) {
                if (!response || !response.ok || response.status !== 200) return;
                if (response.type === 'opaque' || response.type === 'opaqueredirect') return;

                var contentType = '';
                var cacheControl = '';
                try { contentType = (response.headers.get('content-type') || '').toLowerCase(); } catch (e) { /* ignore */ }
                try { cacheControl = (response.headers.get('cache-control') || '').toLowerCase(); } catch (e) { /* ignore */ }
                if (contentType.indexOf('text/html') === -1) return;
                if (cacheControl.indexOf('no-store') !== -1) return;

                var finalPath = '';
                try { finalPath = new URL(response.url, window.location.href).pathname; } catch (e) { finalPath = ''; }
                if (finalPath && !isPortalPath(finalPath)) return;

                var requestUrl;
                try { requestUrl = new URL(path, window.location.origin).href; } catch (e) { requestUrl = path; }
                try {
                    return cache.put(new Request(requestUrl, { credentials: 'same-origin' }), response.clone());
                } catch (e) { /* ignore uncloneable response */ }
            }).catch(function () { /* ignore network errors */ });
        } catch (e) { /* ignore */ }
    }

    function prewarmCoursePages(snapshot) {
        if (!isOnline() || !snapshot || !snapshot.data) return;
        if (!window.caches || !window.caches.open) return;
        var courses = snapshot.data.courses;
        if (!courses || !courses.length) return;
        try {
            window.caches.open(PORTAL_CACHE).then(function (cache) {
                for (var i = 0; i < courses.length && i < 12; i++) {
                    var id = courses[i] && courses[i].registrationId;
                    if (id) cachePortalPage(cache, '/portal/courses/' + id);
                }
            }).catch(function () { /* ignore */ });
        } catch (e) { /* ignore */ }
    }

    function prewarmPortalPages() {
        if (!isOnline()) return;
        if (!window.caches || !window.caches.open) return;
        if (sessionGet(PREWARM_KEY) === '1') return;
        sessionSet(PREWARM_KEY, '1');
        try {
            window.caches.open(PORTAL_CACHE).then(function (cache) {
                for (var i = 0; i < PREWARM_PAGES.length; i++) {
                    cachePortalPage(cache, PREWARM_PAGES[i]);
                }
            }).catch(function () { /* ignore */ });
        } catch (e) { /* ignore */ }
        prewarmCoursePages(readSnapshot(getStudentId()));
    }

    function formNeedsNetwork(form) {
        var method = (form.getAttribute('method') || 'get').toLowerCase();
        if (method === 'post') return true;
        return !!(form.hasAttribute && form.hasAttribute('data-requires-network'));
    }

    function blockEvent(event) {
        if (event.preventDefault) event.preventDefault();
        if (event.stopImmediatePropagation) event.stopImmediatePropagation();
        else if (event.stopPropagation) event.stopPropagation();
    }

    function onDocumentSubmit(event) {
        var form = event.target;
        if (!form || form.nodeName !== 'FORM') return;
        // Logout has its own handler so an offline sign-out can clean up instead of being blocked.
        if (form.hasAttribute && form.hasAttribute('data-portal-logout')) return;
        if (isOnline()) return;
        if (!formNeedsNetwork(form)) return;
        blockEvent(event);
        showOfflineMessage();
    }

    function onDocumentClick(event) {
        if (isOnline()) return;
        var node = event.target;
        var link = null;
        while (node && node !== document) {
            if (node.nodeName === 'A' && node.hasAttribute && node.hasAttribute('data-requires-network')) {
                link = node;
                break;
            }
            node = node.parentNode;
        }
        if (!link) return;
        blockEvent(event);
        showOfflineMessage();
    }

    function onLogoutSubmit(event) {
        var form = event.target;
        if (!form || form.nodeName !== 'FORM') return;
        if (!form.hasAttribute || !form.hasAttribute('data-portal-logout')) return;

        if (isOnline()) {
            // Let the server revoke the cookie and send Clear-Site-Data. Local data is wiped only
            // after the service worker confirms the logout, never before.
            return;
        }

        // Offline there is no server to revoke the session, so drop everything locally and leave
        // for the sign-in page with a flag it can explain.
        blockEvent(event);
        sessionSet(OFFLINE_LOGOUT_FLAG, '1');
        showToast('تم تسجيل الخروج من هذا الجهاز. سجّل الدخول من جديد عند توفر الاتصال.', 4500);
        var navigated = false;
        var leave = function () {
            if (navigated) return;
            navigated = true;
            try {
                if (window.location.replace) window.location.replace('/portal/login?offlineLogout=1');
                else window.location.href = '/portal/login?offlineLogout=1';
            } catch (e) { /* ignore */ }
        };
        // Redirect once cleanup settles, but never let a blocked IndexedDB trap the user here.
        setTimeout(leave, 1500);
        Promise.all([clearPortalLocalData(true), deletePortalCaches()]).then(leave, leave);
    }

    function bindNetworkGuards() {
        document.addEventListener('submit', onDocumentSubmit, true);
        document.addEventListener('click', onDocumentClick, true);
        document.addEventListener('submit', onLogoutSubmit, true);
    }

    function bindServiceWorkerMessages() {
        try {
            if (!('serviceWorker' in navigator) || !navigator.serviceWorker) return;
            navigator.serviceWorker.addEventListener('message', function (event) {
                var data = event && event.data;
                if (!data) return;
                if (data.type === 'PORTAL_LOGGED_OUT') {
                    clearPortalLocalData(true);
                    deletePortalCaches();
                    return;
                }
                if (data.type === 'PORTAL_SESSION_EXPIRED') {
                    clearPortalLocalData(true);
                    deletePortalCaches();
                    showToast('انتهت الجلسة. يرجى تسجيل الدخول مرة أخرى.', 6000);
                    setTimeout(function () {
                        try { window.location.href = '/portal/login'; } catch (e) { /* ignore */ }
                    }, 900);
                }
            });
        } catch (e) { /* ignore */ }
    }

    function normalizeArabic(value) {
        if (value === null || value === undefined) return '';
        var text = String(value);
        try { if (text.normalize) text = text.normalize('NFKD'); } catch (e) { /* ignore */ }
        text = text.replace(/[\u0610-\u061A\u064B-\u065F\u0670\u06D6-\u06ED]/g, '');
        text = text.replace(/\u0640/g, '');
        text = text.replace(/[\u0623\u0625\u0622\u0671]/g, '\u0627');
        text = text.replace(/\u0649/g, '\u064A');
        text = text.replace(/\u0629/g, '\u0647');
        text = text.replace(/\u0624/g, '\u0648');
        text = text.replace(/\u0626/g, '\u064A');
        return text.replace(/^\s+|\s+$/g, '').toLowerCase();
    }

    function originalIndex(item) {
        var value = parseInt(item.getAttribute('data-original-index'), 10);
        return isNaN(value) ? 0 : value;
    }

    function itemName(item) {
        var value = item.getAttribute('data-name');
        if (!value) value = item.getAttribute('data-text');
        if (!value) value = item.textContent || '';
        return String(value).replace(/^\s+|\s+$/g, '');
    }

    function compareName(a, b) {
        var left = itemName(a);
        var right = itemName(b);
        try { return left.localeCompare(right, 'ar'); } catch (e) { /* fall through */ }
        left = left.toLowerCase();
        right = right.toLowerCase();
        return left < right ? -1 : (left > right ? 1 : 0);
    }

    function dateValue(item) {
        var raw = item.getAttribute('data-date');
        if (!raw) return 0;
        var parsed = Date.parse(raw);
        return isNaN(parsed) ? 0 : parsed;
    }

    function compareDate(a, b) {
        return dateValue(a) - dateValue(b);
    }

    function priorityValue(item) {
        var value = parseFloat(item.getAttribute('data-priority'));
        return isNaN(value) ? 0 : value;
    }

    function compareItems(a, b, mode) {
        var result = 0;
        if (mode === 'name-asc') result = compareName(a, b);
        else if (mode === 'name-desc') result = compareName(b, a);
        else if (mode === 'date-asc') result = compareDate(a, b);
        else if (mode === 'date-desc') result = compareDate(b, a);
        else if (mode === 'priority') {
            var pa = priorityValue(a);
            var pb = priorityValue(b);
            result = pb - pa;
            if (result === 0) result = compareDate(b, a);
        } else {
            result = originalIndex(a) - originalIndex(b);
        }
        if (result === 0) result = originalIndex(a) - originalIndex(b);
        return result;
    }

    function setItemVisible(item, visible) {
        try {
            if (item.style && item.__ecertOriginalDisplay === undefined) {
                item.__ecertOriginalDisplay = item.style.display || '';
            }
            if (visible) {
                item.hidden = false;
                if (item.style) item.style.display = item.__ecertOriginalDisplay || '';
            } else {
                item.hidden = true;
                if (item.style) item.style.display = 'none';
            }
        } catch (e) { /* ignore */ }
    }

    function collectItems(list) {
        var items = [];
        var children = list.children || [];
        for (var i = 0; i < children.length; i++) {
            var child = children[i];
            if (!child || child.nodeType !== 1) continue;
            if (child.hasAttribute && child.hasAttribute('data-portal-empty')) continue;
            if (child.hasAttribute && (
                child.hasAttribute('data-name') ||
                child.hasAttribute('data-text') ||
                child.hasAttribute('data-date') ||
                child.hasAttribute('data-status') ||
                child.hasAttribute('data-kind') ||
                child.hasAttribute('data-category') ||
                child.hasAttribute('data-priority')
            )) {
                items.push(child);
            }
        }

        for (var k = 0; k < items.length; k++) {
            if (!items[k].hasAttribute('data-original-index')) {
                items[k].setAttribute('data-original-index', String(k));
            }
            if (items[k].__ecertOriginalDisplay === undefined) {
                items[k].__ecertOriginalDisplay = items[k].style ? items[k].style.display : '';
            }
        }
        return items;
    }

    function findList(scope) {
        var lists = document.querySelectorAll ? document.querySelectorAll('[data-portal-list]') : [];
        for (var i = 0; i < lists.length; i++) {
            if (lists[i].getAttribute('data-portal-list') === scope) return lists[i];
        }
        return null;
    }

    function findEmpty(scope) {
        var nodes = document.querySelectorAll ? document.querySelectorAll('[data-portal-empty]') : [];
        for (var i = 0; i < nodes.length; i++) {
            if (nodes[i].getAttribute('data-portal-empty') === scope) return nodes[i];
        }
        return null;
    }

    function debounce(fn, wait) {
        var timer = null;
        return function () {
            var context = this;
            var args = arguments;
            if (timer) {
                try { clearTimeout(timer); } catch (e) { /* ignore */ }
            }
            timer = setTimeout(function () {
                timer = null;
                try { fn.apply(context, args); } catch (e) { /* ignore */ }
            }, wait || 150);
        };
    }

    function ensureLiveRegion(toolbar, scope) {
        if (toolbar.__ecertLiveRegion) return toolbar.__ecertLiveRegion;
        var region = document.createElement ? document.createElement('p') : null;
        if (!region) return null;
        region.className = 'pt-filter-status visually-hidden';
        region.setAttribute('role', 'status');
        region.setAttribute('aria-live', 'polite');
        region.setAttribute('aria-atomic', 'true');
        region.setAttribute('data-portal-filter-status', scope);
        region.style.cssText = 'position:absolute;width:1px;height:1px;padding:0;margin:-1px;'
            + 'overflow:hidden;clip:rect(0,0,0,0);white-space:nowrap;border:0;';
        try {
            if (toolbar.parentNode) toolbar.parentNode.insertBefore(region, toolbar.nextSibling);
            else toolbar.appendChild(region);
        } catch (e) { /* ignore */ }
        toolbar.__ecertLiveRegion = region;
        return region;
    }

    function announceResults(toolbar, scope, visibleCount, total) {
        var region = ensureLiveRegion(toolbar, scope);
        if (!region) return;
        var message = visibleCount === 0
            ? 'لا توجد نتائج مطابقة.'
            : ('عرض ' + visibleCount + ' من ' + total);
        if (region.textContent !== message) region.textContent = message;
    }

    function applyScope(toolbar, list, scope, announce) {
        var items = collectItems(list);

        var searchValue = '';
        var searchInput = toolbar.querySelector ? toolbar.querySelector('input[data-role="search"]') : null;
        if (searchInput) searchValue = normalizeArabic(searchInput.value);

        var filters = toolbar.querySelectorAll ? toolbar.querySelectorAll('select[data-role="filter"]') : [];
        var sortSelect = toolbar.querySelector ? toolbar.querySelector('select[data-role="sort"]') : null;
        var sortMode = sortSelect ? sortSelect.value : 'default';

        var visibleCount = 0;
        for (var i = 0; i < items.length; i++) {
            var item = items[i];
            var matches = true;

            if (searchValue) {
                var haystack = item.getAttribute('data-text');
                if (!haystack) haystack = item.textContent || '';
                if (normalizeArabic(haystack).indexOf(searchValue) === -1) matches = false;
            }

            if (matches) {
                for (var f = 0; f < filters.length; f++) {
                    var key = filters[f].getAttribute('data-filter-key');
                    var value = filters[f].value;
                    if (!key || !value) continue;
                    if (item.getAttribute('data-' + key) !== value) {
                        matches = false;
                        break;
                    }
                }
            }

            if (matches) visibleCount++;
            setItemVisible(item, matches);
        }

        // Default order keeps the server-rendered DOM untouched; sorting is opt-in. A single
        // DocumentFragment move avoids a layout thrash per item.
        if (sortMode && sortMode !== 'default') {
            var ordered = items.slice(0);
            ordered.sort(function (a, b) { return compareItems(a, b, sortMode); });
            var fragment = document.createDocumentFragment ? document.createDocumentFragment() : null;
            if (fragment) {
                for (var o = 0; o < ordered.length; o++) {
                    try { fragment.appendChild(ordered[o]); } catch (e) { /* ignore */ }
                }
                try { list.appendChild(fragment); } catch (e) { /* ignore */ }
            } else {
                for (var p = 0; p < ordered.length; p++) {
                    try { list.appendChild(ordered[p]); } catch (e) { /* ignore */ }
                }
            }
        }

        var empty = findEmpty(scope);
        if (empty) {
            empty.hidden = visibleCount !== 0;
            if (empty.style) empty.style.display = visibleCount === 0 ? '' : 'none';
        }

        if (announce) announceResults(toolbar, scope, visibleCount, items.length);
    }

    function setupScope(toolbar) {
        var scope = toolbar.getAttribute('data-portal-filter-scope');
        if (!scope) return;
        var list = findList(scope);
        if (!list) return;

        ensureLiveRegion(toolbar, scope);

        var apply = function () {
            var currentList = findList(scope);
            if (currentList) applyScope(toolbar, currentList, scope, true);
        };
        if (toolbar.__ecertFilterApply) {
            toolbar.__ecertFilterApply();
            return;
        }
        toolbar.__ecertFilterApply = apply;
        var debouncedApply = debounce(apply, 150);
        var controls = toolbar.querySelectorAll
            ? toolbar.querySelectorAll('[data-role="search"],[data-role="filter"],[data-role="sort"]')
            : [];
        for (var i = 0; i < controls.length; i++) {
            var role = controls[i].getAttribute('data-role');
            if (role === 'search') {
                controls[i].addEventListener('input', debouncedApply);
                controls[i].addEventListener('change', apply);
            } else {
                controls[i].addEventListener('change', apply);
            }
        }
        // The first pass hides rows without announcing, so screen readers are not interrupted on load.
        applyScope(toolbar, list, scope, false);
    }

    function initFilters() {
        var toolbars = document.querySelectorAll ? document.querySelectorAll('[data-portal-filter-scope]') : [];
        for (var i = 0; i < toolbars.length; i++) setupScope(toolbars[i]);
    }

    function init() {
        applyStandaloneClass();
        enforceAccountIsolation();
        applyConnectivity();

        var toast = byId('portalOfflineToast');
        if (toast && toast.hidden && toast.style) {
            toast.style.display = 'none';
        }

        bindNetworkGuards();
        bindServiceWorkerMessages();
        initFilters();
        hydrateSnapshot().then(function () {
            refreshSnapshot();
            prewarmPortalPages();
        });
    }

    window.addEventListener('online', function () {
        try {
            setBanner(false);
            showToast('عاد الاتصال بالإنترنت', 3500);
            refreshSnapshot();
            prewarmPortalPages();
        } catch (e) { /* ignore */ }
    });

    window.addEventListener('offline', function () {
        try { setBanner(true); } catch (e) { /* ignore */ }
    });

    window.ECertPortal = {
        isOnline: isOnline,
        showOfflineMessage: showOfflineMessage,
        refreshSnapshot: refreshSnapshot,
        refreshFilters: initFilters
    };

    // Applied before DOMContentLoaded so the installed app shell paints without a flash.
    applyStandaloneClass();

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', function () {
            try { init(); } catch (e) { /* ignore */ }
        });
    } else {
        try { init(); } catch (e) { /* ignore */ }
    }
})();
