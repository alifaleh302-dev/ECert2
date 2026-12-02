/*
 * ECert service worker.
 * Served from /sw.js so its scope covers the whole origin (public/student + admin).
 *
 * Caching policy:
 *  - Install-time shell cache: offline page is mandatory; manifests/icons are best-effort.
 *  - Navigations: network-first, never cached; offline fallback is /offline.html.
 *  - Static assets (/css/, /js/, /icons/, /lib/): cache-first, same-origin GET only.
 *  - Everything else (API JSON, forms, session/CSRF, admin/login HTML): network-only.
 *  - Never cache responses marked `Cache-Control: no-store` or any HTML response.
 */

const CACHE_VERSION = 'ecert-shell-v1';
const CACHE_PREFIX = 'ecert-shell-';
const OFFLINE_URL = '/offline.html';

const PRECACHE_REQUIRED = [OFFLINE_URL];

const PRECACHE_OPTIONAL = [
    '/manifest.webmanifest',
    '/admin-manifest.webmanifest',
    '/icons/student/icon-192.png',
    '/icons/student/icon-512.png',
    '/icons/admin/icon-192.png',
    '/icons/admin/icon-512.png'
];

const STATIC_PREFIXES = ['/css/', '/js/', '/icons/', '/lib/'];

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(CACHE_VERSION);

        // The offline page must exist, otherwise install legitimately fails.
        await cache.addAll(PRECACHE_REQUIRED.map((url) => new Request(url, { cache: 'reload' })));

        // Optional shell assets must never brick the service worker.
        await Promise.allSettled(
            PRECACHE_OPTIONAL.map((url) => cache.add(new Request(url, { cache: 'reload' })))
        );

        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => key.startsWith(CACHE_PREFIX) && key !== CACHE_VERSION)
                .map((key) => caches.delete(key))
        );
        await self.clients.claim();
    })());
});

self.addEventListener('message', (event) => {
    if (event.data && event.data.type === 'SKIP_WAITING') {
        self.skipWaiting();
    }
});

function isSameOrigin(url) {
    return url.origin === self.location.origin;
}

function isStaticAsset(url) {
    return STATIC_PREFIXES.some((prefix) => url.pathname.startsWith(prefix));
}

function isNavigationRequest(request) {
    return request.mode === 'navigate' || request.destination === 'document';
}

function isCacheableResponse(response) {
    if (!response || !response.ok) return false;
    if (response.type === 'opaque' || response.status === 206) return false;

    const cacheControl = (response.headers.get('cache-control') || '').toLowerCase();
    if (cacheControl.includes('no-store')) return false;

    // Never persist HTML: admin/login/dashboard pages and error pages stay live-only.
    const contentType = (response.headers.get('content-type') || '').toLowerCase();
    if (contentType.includes('text/html')) return false;

    return true;
}

async function putInCache(request, response) {
    if (!isCacheableResponse(response)) return;
    try {
        const cache = await caches.open(CACHE_VERSION);
        await cache.put(request, response.clone());
    } catch (_) {
        // Quota errors, uncloneable bodies, etc. must never break the response path.
    }
}

async function cacheFirst(request) {
    try {
        const cache = await caches.open(CACHE_VERSION);
        const cached = await cache.match(request);
        if (cached) return cached;
    } catch (_) {
        // Fall through to the network if the Cache API is unavailable.
    }

    const response = await fetch(request);
    await putInCache(request, response);
    return response;
}

async function networkFirstNavigation(request) {
    try {
        return await fetch(request);
    } catch (_) {
        const cached = (await caches.match(OFFLINE_URL, { cacheName: CACHE_VERSION }))
            || (await caches.match(OFFLINE_URL));

        if (cached) return cached;

        return new Response(
            '<!doctype html><html lang="ar" dir="rtl"><meta charset="utf-8">'
            + '<title>غير متصل</title><body style="font-family:system-ui,sans-serif;'
            + 'text-align:center;padding:48px;color:#08322c">'
            + '<h1 style="font-size:1.25rem">أنت غير متصل بالإنترنت حالياً</h1>'
            + '<p>يرجى التحقق من الاتصال والمحاولة مرة أخرى.</p></body></html>',
            { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8' } }
        );
    }
}

self.addEventListener('fetch', (event) => {
    const request = event.request;

    if (request.method !== 'GET') return;

    let url;
    try {
        url = new URL(request.url);
    } catch (_) {
        return;
    }

    if (url.protocol !== 'http:' && url.protocol !== 'https:') return;

    // Cross-origin requests are left entirely to the browser.
    if (!isSameOrigin(url)) return;

    if (isNavigationRequest(request)) {
        event.respondWith(networkFirstNavigation(request));
        return;
    }

    if (isStaticAsset(url)) {
        event.respondWith(cacheFirst(request));
        return;
    }

    // Dynamic same-origin traffic (API JSON, form posts, downloads): network-only.
    event.respondWith(fetch(request).catch(() => Response.error()));
});
