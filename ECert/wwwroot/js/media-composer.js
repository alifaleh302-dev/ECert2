(() => {
    'use strict';
    const form = document.querySelector('[data-media-composer]');
    if (!form) return;
    const find = (selector) => form.querySelector(selector);
    const editor = find('[data-editor]');
    const markup = find('[data-markup]');
    const plain = find('#Body');
    const area = find('[data-editor-area]');
    const formats = find('[data-format]');
    const toggle = find('[data-format-toggle]');
    const title = find('#Title');
    const channelMenu = find('[data-channels]');
    const channelClose = find('[data-channel-close]');
    const linkDialog = find('[data-link-dialog]');
    const linkInput = find('[data-link-input]');
    const linkError = find('[data-link-error]');
    const reviewDialog = find('[data-review-dialog]');
    const fileInput = find('#coverFile');
    const coverCard = find('[data-cover-card]');
    const coverImage = find('[data-cover-image]');
    const existingCover = coverImage.getAttribute('src') || '';
    const coverRemoved = find('[data-cover-remove-value]');
    const coverName = find('[data-cover-name]');
    const coverError = find('[data-cover-error]');
    const removeCover = find('[data-cover-remove]');
    const coverCount = find('[data-cover-count]');
    const coverAdd = find('[data-cover-add]');
    let savedRange;
    let pinned = false;
    let previewVersion = 0;

    function safeLink(value) {
        try {
            const url = new URL(value);
            return (url.protocol === 'https:' || url.protocol === 'http:') && !url.username && !url.password ? url.href : '';
        } catch { return ''; }
    }

    function syncEditor() {
        if (editor.hidden) return;
        const body = document.implementation.createDocument(null, 'body-v1');
        const aliases = new Map([['B', 'strong'], ['I', 'em'], ['STRONG', 'strong'], ['EM', 'em'],
            ['P', 'p'], ['DIV', 'div'], ['BR', 'br'], ['UL', 'ul'], ['LI', 'li'], ['A', 'a']]);
        function append(source, target, depth) {
            for (const child of source.childNodes) {
                if (child.nodeType === Node.TEXT_NODE) {
                    target.append(body.createTextNode(child.data));
                    continue;
                }
                if (child.nodeType !== Node.ELEMENT_NODE) continue;
                let name = aliases.get(child.tagName);
                const href = name === 'a' ? safeLink(child.getAttribute('href')) : '';
                if ((name === 'a' && !href) || (name === 'li' && target.nodeName !== 'ul')) name = undefined;
                if (!name || depth >= 14) {
                    append(child, target, depth);
                    continue;
                }
                const element = body.createElement(name);
                if (href) element.setAttribute('href', href);
                target.append(element);
                append(child, element, depth + 1);
            }
        }
        plain.value = editor.innerText.replaceAll('\u00a0', ' ').trim();
        append(editor, body.documentElement, 0);
        markup.value = plain.value ? new XMLSerializer().serializeToString(body) : '';
        if (plain.value) editor.removeAttribute('aria-invalid');
    }

    function validSelection() {
        const selection = window.getSelection();
        if (!selection || !selection.rangeCount || !editor.contains(selection.anchorNode) || !editor.contains(selection.focusNode)) return null;
        return selection.getRangeAt(0);
    }

    function updateFormats() {
        const range = validSelection();
        if (range) savedRange = range.cloneRange();
        if (!range && (formats.contains(document.activeElement) || linkDialog.open)) return;
        formats.hidden = !(pinned || (range && !range.collapsed));
        toggle.setAttribute('aria-expanded', String(!formats.hidden));
        if (formats.hidden) return;
        const rect = (range && !range.collapsed ? range.getBoundingClientRect() : editor.getBoundingClientRect());
        const box = area.getBoundingClientRect();
        const preferred = rect.right - box.left - formats.offsetWidth;
        const x = Math.max(0, Math.min(box.width - formats.offsetWidth, preferred));
        const y = range && !range.collapsed ? rect.bottom - box.top + 6 : editor.offsetTop + 4;
        formats.style.left = `${x}px`;
        formats.style.top = `${Math.min(box.height - formats.offsetHeight, y)}px`;
        for (const button of formats.querySelectorAll('[aria-pressed]')) {
            button.setAttribute('aria-pressed', String(document.queryCommandState(button.dataset.command)));
        }
    }

    function restoreCaret() {
        editor.focus({ preventScroll: true });
        const selection = window.getSelection();
        if (!selection) return;
        if (!savedRange || !editor.contains(savedRange.startContainer) || !editor.contains(savedRange.endContainer)) {
            savedRange = document.createRange();
            savedRange.selectNodeContents(editor);
            savedRange.collapse(false);
        }
        selection.removeAllRanges();
        selection.addRange(savedRange);
    }

    function command(name, value = null) {
        restoreCaret();
        // Preserve the browser's selection and undo stack on both desktop and mobile.
        document.execCommand(name, false, value);
        syncEditor();
        updateFormats();
    }

    if (typeof document.execCommand === 'function' && typeof document.queryCommandState === 'function') {
        editor.hidden = false;
        plain.hidden = true;
        toggle.hidden = false;
        editor.addEventListener('input', syncEditor);
        editor.addEventListener('paste', (event) => {
            event.preventDefault();
            savedRange = validSelection()?.cloneRange() ?? savedRange;
            command('insertText', event.clipboardData?.getData('text/plain') ?? '');
        });
        editor.addEventListener('drop', (event) => event.preventDefault());
        document.addEventListener('selectionchange', updateFormats);
        window.addEventListener('resize', updateFormats);
        toggle.addEventListener('click', () => { pinned = !pinned; updateFormats(); });
        formats.addEventListener('pointerdown', (event) => event.preventDefault());
        formats.addEventListener('click', (event) => {
            const button = event.target.closest('[data-command]');
            if (!button) return;
            if (button.dataset.command === 'createLink') {
                if (typeof linkDialog.showModal !== 'function') return;
                linkInput.disabled = false;
                linkInput.value = '';
                linkError.hidden = true;
                linkDialog.showModal();
                linkInput.focus();
                return;
            }
            command(button.dataset.command);
        });
        function applyLink() {
            const url = safeLink(linkInput.value.trim());
            if (!url) { linkError.hidden = false; linkInput.focus(); return; }
            linkInput.value = '';
            linkDialog.close();
            if (!savedRange || savedRange.collapsed) {
                const anchor = document.createElement('a');
                anchor.href = url;
                anchor.textContent = url;
                command('insertHTML', anchor.outerHTML);
            } else command('createLink', url);
        }
        find('[data-link-close]').addEventListener('click', () => { linkInput.value = ''; linkDialog.close(); });
        find('[data-link-accept]').addEventListener('click', applyLink);
        linkInput.addEventListener('keydown', (event) => {
            if (event.key === 'Enter') { event.preventDefault(); applyLink(); }
        });
        linkDialog.addEventListener('close', () => { linkInput.value = ''; linkInput.disabled = true; });
    }

    channelClose.hidden = false;
    channelClose.addEventListener('click', () => { channelMenu.open = false; channelMenu.querySelector('summary').focus(); });
    document.addEventListener('pointerdown', (event) => { if (!channelMenu.contains(event.target)) channelMenu.open = false; });
    channelMenu.addEventListener('keydown', (event) => {
        if (event.key === 'Escape' && channelMenu.open) { channelMenu.open = false; channelMenu.querySelector('summary').focus(); }
    });

    function syncCover() {
        const version = ++previewVersion;
        const file = fileInput.files?.[0];
        const url = coverRemoved.value === 'true' ? '' : existingCover;
        const hasCover = Boolean(file || url);
        coverCard.hidden = !hasCover;
        coverCount.textContent = hasCover ? '1' : '0';
        coverAdd.textContent = hasCover ? 'استبدال الصورة' : 'إضافة مرفق';
        coverName.textContent = file?.name.replace(/\.[^.]+$/, '') || 'صورة الغلاف';
        if (file) {
            coverImage.removeAttribute('src');
            const reader = new FileReader();
            reader.addEventListener('load', () => {
                if (version === previewVersion) coverImage.src = String(reader.result);
            });
            reader.readAsDataURL(file);
        } else if (url) coverImage.src = url;
        else coverImage.removeAttribute('src');
    }
    fileInput.addEventListener('change', () => {
        coverError.textContent = '';
        const file = fileInput.files?.[0];
        if (file && (file.size > 5 * 1024 * 1024 || !['image/jpeg', 'image/png', 'image/webp', 'image/gif'].includes(file.type))) {
            fileInput.value = '';
            coverError.textContent = 'اختر صورة JPG أو PNG أو WEBP أو GIF لا تزيد على 5 ميجابايت.';
        }
        syncCover();
    });
    removeCover.hidden = false;
    removeCover.addEventListener('click', () => {
        fileInput.value = '';
        coverRemoved.value = 'true';
        coverError.textContent = '';
        syncCover();
        fileInput.focus();
    });
    form.classList.add('is-enhanced');
    syncCover();

    if (reviewDialog) find('[data-review-close]').addEventListener('click', () => reviewDialog.close());
    form.addEventListener('submit', (event) => {
        syncEditor();
        if (!plain.value.trim() && !editor.hidden) {
            event.preventDefault();
            editor.setAttribute('aria-invalid', 'true');
            find('#mc-body-error').textContent = 'نص المحتوى مطلوب';
            editor.focus();
            return;
        }
        if (event.submitter?.matches('[data-review-trigger]') && typeof reviewDialog?.showModal === 'function') {
            event.preventDefault();
            find('[data-review-title]').textContent = title.value.trim();
            reviewDialog.showModal();
        }
    });
})();
