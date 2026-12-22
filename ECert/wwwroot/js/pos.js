(function () {
    'use strict';

    const config = window.POS_CONFIG || {};
    const invoices = JSON.parse(document.getElementById('posData')?.textContent || '[]');
    const currency = config.currency || 'ر.ي';

    const $ = (sel, root = document) => root.querySelector(sel);
    const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
    const icon = (name) => `<svg class="icon"><use href="#i-${name}"></use></svg>`;
    const money = (n) => new Intl.NumberFormat('en-US').format(Math.round(Number(n) || 0));
    const escapeHtml = (value) => String(value ?? '')
        .replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;').replaceAll("'", '&#039;');
    const initials = (name) => {
        const parts = String(name || '').trim().split(/\s+/).filter(Boolean);
        if (!parts.length) return '؟';
        return parts.length > 1 ? `${parts[0][0]}${parts[1][0]}` : parts[0].slice(0, 2);
    };
    const remaining = (inv) => Math.max(0, Number(inv.remaining) || 0);
    const statusOf = (inv) => Number(inv.paid) > 0 ? 'partial' : 'unpaid';
    const statusLabel = (status) => status === 'paid' ? 'مدفوعة' : status === 'partial' ? 'جزئية' : 'غير مدفوعة';
    const statusClass = (status) => status === 'paid' ? 'status-badge--paid' : status === 'partial' ? 'status-badge--partial' : 'status-badge--unpaid';
    const methodLabel = (method) => ({ cash: 'نقد', bank: 'تحويل بنكي', wallet: 'محفظة إلكترونية', card: 'بطاقة' }[method] || method);
    const methodValue = (method) => ({ cash: 'Cash', bank: 'BankTransfer', wallet: 'EWallet', card: 'Card' }[method] || 'Cash');
    const identityPending = (inv) => Boolean(inv && inv.identity === 'unresolved');
    const selectedInvoice = () => invoices.find((i) => String(i.id) === String(state.selectedInvoiceId)) || null;

    const courses = Array.isArray(config.registrationCourses) ? config.registrationCourses : [];
    const academicCatalog = config.academicCatalog || { universities: [], colleges: [], specializations: [], levels: [] };
    const state = {
        filter: config.initialFilter || 'open',
        search: config.initialSearch || '',
        selectedInvoiceId: null,
        method: 'cash',
        notes: '',
        mode: 'payments',
        regType: 'existing',
        selectedStudentId: null,
        studentResults: [],
        studentQuery: '',
        selectedCourseId: courses[0]?.courseId ?? null,
        selectedBatchId: null,
        courseQuery: '',
        courseActiveIndex: 0,
        certificateSelected: true,
        regMethod: 'cash',
        mobileStep: 1,
        newStudent: { name: '', phone: '', gender: '', email: '' },
        academic: { universityId: '', collegeId: '', specializationId: '', levelId: '' }
    };

    const isMobile = () => window.matchMedia('(max-width: 760px)').matches;
    const mobileStack = [];

    function pushMobileLayer(layer) {
        if (!isMobile()) return;
        if (mobileStack[mobileStack.length - 1] === layer) return;
        mobileStack.push(layer);
        history.pushState({ posLayer: layer }, '');
        applyMobileLayer(layer, true);
    }

    function setPaymentSheetOpen(open) {
        $('#paymentsView').classList.toggle('is-payment-open', open);
        const backdrop = $('#paymentBackdrop');
        if (backdrop) backdrop.classList.toggle('is-open', open);
        document.body.classList.toggle('pos-sheet-open', open);
    }

    function applyMobileLayer(layer, open) {
        if (layer === 'payment') {
            setPaymentSheetOpen(open);
            if (!open) {
                state.selectedInvoiceId = null;
                renderPaymentSummary();
                setTimeout(() => $('#invoiceSearch')?.focus(), 60);
            }
        } else if (layer === 'queue') {
            $('#queueSheet').hidden = !open;
        }
    }

    function closePaymentSheet() {
        setPaymentSheetOpen(false);
        state.selectedInvoiceId = null;
        const idx = mobileStack.lastIndexOf('payment');
        if (idx >= 0) mobileStack.splice(idx, 1);
        renderPaymentSummary();
    }

    const selectedCourse = () => courses.find((c) => String(c.courseId) === String(state.selectedCourseId)) || null;
    const selectedBatch = () => {
        const course = selectedCourse();
        return (course?.batches || []).find((b) => String(b.batchId) === String(state.selectedBatchId)) || null;
    };
    const batchAvailable = (batch) => Boolean(batch && !batch.isFull);
    const selectedStudent = () => state.studentResults.find((s) => String(s.id) === String(state.selectedStudentId)) || null;
    const enrolledCourseIds = () => new Set((selectedStudent()?.enrolledCourseIds || []).map(Number));
    const availableCourses = () => {
        const taken = enrolledCourseIds();
        return courses.filter((course) => !taken.has(Number(course.courseId)));
    };
    const courseRequiresAcademic = () => selectedCourse()?.requiresAcademicDetails === true;
    const academicComplete = () => Boolean(
        state.academic.universityId && state.academic.collegeId &&
        state.academic.specializationId && state.academic.levelId);
    const academicNames = () => {
        const find = (list, key, id) => (list || []).find((item) => String(item[key]) === String(id));
        const university = find(academicCatalog.universities, 'universityId', state.academic.universityId);
        const college = find(academicCatalog.colleges, 'collegeId', state.academic.collegeId);
        const specialization = find(academicCatalog.specializations, 'academicSpecializationId', state.academic.specializationId);
        const level = find(academicCatalog.levels, 'academicLevelOptionId', state.academic.levelId);
        return {
            university: university?.name || '',
            college: college?.name || '',
            specialization: specialization?.name || '',
            level: level?.name || ''
        };
    };

    function fillAcademicSelect(select, items, itemKey, stateKey, nameKey, placeholder) {
        if (!select) return;
        select.innerHTML = `<option value="">${placeholder}</option>` + (items || [])
            .map((item) => `<option value="${item[itemKey]}">${escapeHtml(item[nameKey])}</option>`).join('');
        const value = state.academic[stateKey];
        select.value = items?.some((item) => String(item[itemKey]) === String(value)) ? String(value) : '';
        select.disabled = !(items || []).length;
    }

    function renderAcademicPanel() {
        const panel = $('#academicPanel');
        if (!panel) return;
        const required = courseRequiresAcademic();
        const fromStudent = state.regType === 'existing' && Boolean(selectedStudent()) && academicComplete();
        panel.hidden = !required || fromStudent;
        const note = $('#academicNote');
        if (note) {
            note.hidden = !(required && fromStudent);
            if (required && fromStudent) {
                const names = academicNames();
                note.textContent = `مأخوذة من ملف الطالب: ${names.university} · ${names.college} · ${names.specialization} · ${names.level}`;
            }
        }
        if (!required) return;

        const universities = academicCatalog.universities || [];
        if (!universities.some((u) => String(u.universityId) === String(state.academic.universityId))) {
            state.academic.universityId = '';
        }
        const colleges = (academicCatalog.colleges || [])
            .filter((c) => String(c.universityId) === String(state.academic.universityId));
        if (!colleges.some((c) => String(c.collegeId) === String(state.academic.collegeId))) {
            state.academic.collegeId = '';
        }
        const specializations = (academicCatalog.specializations || [])
            .filter((s) => String(s.collegeId) === String(state.academic.collegeId));
        if (!specializations.some((s) => String(s.academicSpecializationId) === String(state.academic.specializationId))) {
            state.academic.specializationId = '';
        }
        const levels = (academicCatalog.levels || [])
            .filter((l) => String(l.academicSpecializationId) === String(state.academic.specializationId));
        if (!levels.some((l) => String(l.academicLevelOptionId) === String(state.academic.levelId))) {
            state.academic.levelId = '';
        }

        fillAcademicSelect($('#academicUniversity'), universities, 'universityId', 'universityId', 'name', 'اختر الجامعة');
        fillAcademicSelect($('#academicCollege'), colleges, 'collegeId', 'collegeId', 'name', 'اختر الكلية');
        fillAcademicSelect($('#academicSpecialization'), specializations, 'academicSpecializationId', 'specializationId', 'name', 'اختر التخصص');
        fillAcademicSelect($('#academicLevel'), levels, 'academicLevelOptionId', 'levelId', 'name', 'اختر المستوى');
    }

    function setAcademic(field, value) {
        state.academic[field] = value;
        if (field === 'universityId') {
            state.academic.collegeId = '';
            state.academic.specializationId = '';
            state.academic.levelId = '';
        } else if (field === 'collegeId') {
            state.academic.specializationId = '';
            state.academic.levelId = '';
        } else if (field === 'specializationId') {
            state.academic.levelId = '';
        }
        renderAcademicPanel();
        // Remember the chain the employee just picked; it is the default for the next new student.
        if (academicComplete()) writeStore(academicDefaultsKey(), { ...state.academic });
        renderRegistrationSummary();
        updateMobileRegActions();
    }

    function resetAcademic() {
        state.academic = { universityId: '', collegeId: '', specializationId: '', levelId: '' };
        applyAcademicDefaults();
        renderAcademicPanel();
    }

    function applyAcademicDefaults() {
        if (academicComplete()) return;
        const saved = readStore(academicDefaultsKey(), null);
        if (!saved) return;
        state.academic = { ...state.academic, ...saved };
    }

    function prefillAcademicFromStudent(student) {
        state.academic.universityId = student?.universityId ?? '';
        state.academic.collegeId = student?.collegeId ?? '';
        state.academic.specializationId = student?.academicSpecializationId ?? '';
        const level = (academicCatalog.levels || []).find((item) =>
            String(item.academicSpecializationId) === String(state.academic.specializationId) &&
            item.name === student?.academicLevel);
        state.academic.levelId = level?.academicLevelOptionId ?? '';
        renderAcademicPanel();
    }

    function regMethodButton(id, iconName, label, key, active) {
        return `<button class="method ${active === id ? 'is-active' : ''}" data-reg-method="${id}" type="button">${icon(iconName)}<span>${label}</span><kbd>${key}</kbd></button>`;
    }

    // ---------- Course picker ----------
    // The catalogue can hold hundreds of courses, so the till searches a preloaded list
    // instead of browsing a grid: one payload, instant keystroke filtering, no requests.
    const recentCoursesKey = () => `pos.recent.courses.${config.userKey || 'guest'}`;
    const academicDefaultsKey = () => `pos.academic.default.${config.userKey || 'guest'}`;

    function readStore(key, fallback) {
        try {
            const raw = window.localStorage.getItem(key);
            return raw ? JSON.parse(raw) : fallback;
        } catch { return fallback; }
    }

    function writeStore(key, value) {
        try { window.localStorage.setItem(key, JSON.stringify(value)); } catch { /* storage unavailable */ }
    }

    const AR_DIACRITICS = /[\u064B-\u0652\u0670\u0640]/g;
    function normalizeAr(value) {
        return String(value || '')
            .replace(AR_DIACRITICS, '')
            .replace(/[أإآٱ]/g, 'ا')
            .replace(/ى/g, 'ي')
            .replace(/ة/g, 'ه')
            .replace(/\s+/g, ' ')
            .trim()
            .toLowerCase();
    }

    function courseHaystack(course) {
        const batchCodes = (course.batches || []).map((batch) => batch.code || '').join(' ');
        return normalizeAr(`${course.name} ${course.meta || ''} ${batchCodes}`);
    }

    function recentCourseIds() {
        return (readStore(recentCoursesKey(), []) || []).map(Number);
    }

    function rememberCourse(id) {
        const next = [Number(id), ...recentCourseIds().filter((item) => item !== Number(id))].slice(0, 8);
        writeStore(recentCoursesKey(), next);
    }

    function scoreCourse(course, query) {
        const name = normalizeAr(course.name);
        if (name.startsWith(query)) return 100;
        if (name.split(' ').some((word) => word.startsWith(query))) return 80;
        if (name.includes(query)) return 60;
        if (courseHaystack(course).includes(query)) return 40;
        return -1;
    }

    function filteredCourses() {
        const query = normalizeAr(state.courseQuery);
        const list = availableCourses();
        if (!query) {
            const recent = recentCourseIds();
            const rank = (course) => {
                const index = recent.indexOf(Number(course.courseId));
                return index < 0 ? Number.MAX_SAFE_INTEGER : index;
            };
            return {
                items: [...list].sort((a, b) => rank(a) - rank(b)).slice(0, 12),
                total: list.length,
                recent: recent.length > 0
            };
        }
        const ranked = list
            .map((course) => ({ course, score: scoreCourse(course, query) }))
            .filter((row) => row.score >= 0)
            .sort((a, b) => b.score - a.score || a.course.name.localeCompare(b.course.name, 'ar'));
        return { items: ranked.slice(0, 20).map((row) => row.course), total: ranked.length, recent: false };
    }

    function renderCourseResults() {
        const box = $('#courseResults');
        const label = $('#courseCountLabel');
        if (!box) return;
        const { items, total, recent } = filteredCourses();
        const searching = state.courseQuery.trim().length > 0;
        if (label) {
            label.textContent = searching
                ? `${total} نتيجة`
                : (recent ? `${total} دورة · الأحدث استخداماً أولاً` : `${total} دورة متاحة`);
        }
        if (!items.length) {
            box.innerHTML = `<p class="course-results__empty">${courses.length
                ? 'لا توجد دورة مطابقة. جرّب كلمة أخرى، أو تحقق من أن الطالب غير مسجّل في كل الدورات.'
                : 'لا توجد دورات متاحة للتسجيل حالياً.'}</p>`;
            return;
        }
        if (state.courseActiveIndex >= items.length) state.courseActiveIndex = 0;
        box.innerHTML = items.map((course, index) => {
            const selected = String(course.courseId) === String(state.selectedCourseId);
            const openBatches = (course.batches || []).filter(batchAvailable).length;
            return `
            <button class="course-row ${selected ? 'is-active' : ''} ${index === state.courseActiveIndex ? 'is-cursor' : ''}"
                    data-course="${course.courseId}" data-index="${index}" type="button" role="option"
                    aria-selected="${selected}">
                <span class="course-row__main">
                    <b>${escapeHtml(course.name)}</b>
                    <small>${escapeHtml(course.meta || '')}</small>
                </span>
                <span class="course-row__meta">
                    <strong>${money(course.price)} <small>${currency}</small></strong>
                    <em>${openBatches} دفعة متاحة</em>
                </span>
            </button>`;
        }).join('');

        const alreadyEnrolled = state.regType === 'existing'
            ? courses.filter((course) => enrolledCourseIds().has(Number(course.courseId)))
            : [];
        if (alreadyEnrolled.length) {
            box.insertAdjacentHTML('beforeend', `<p class="course-results__note">${icon('alert')}
                الطالب مسجّل بالفعل في: ${alreadyEnrolled.map((course) => escapeHtml(course.name)).join(' · ')} — اختر دورة أخرى، أو انقل القيد من ملف الطالب.</p>`);
        }
    }

    function setCourseQuery(value) {
        state.courseQuery = value;
        state.courseActiveIndex = 0;
        const clear = $('#courseSearchClear');
        if (clear) clear.hidden = !value.trim();
        renderCourseResults();
    }

    function renderBatchStrip() {
        const strip = $('#batchStrip');
        if (!strip) return;
        const list = selectedCourse()?.batches || [];
        if (!list.some((b) => String(b.batchId) === String(state.selectedBatchId) && batchAvailable(b))) {
            const first = list.find(batchAvailable);
            state.selectedBatchId = first ? first.batchId : (list[0]?.batchId ?? null);
        }
        strip.innerHTML = list.length
            ? list.map((batch) => `
                <button class="batch-chip ${String(batch.batchId) === String(state.selectedBatchId) ? 'is-active' : ''} ${batch.isFull ? 'is-full' : ''}" data-batch="${batch.batchId}" type="button" ${batch.isFull ? 'disabled' : ''}>
                    <b>${escapeHtml(batch.code || '')}</b>
                    <small>${batch.isFull ? 'ممتلئة' : batch.seats === null ? 'بلا حد' : `${batch.seats} مقاعد`}</small>
                </button>`).join('')
            : `<p class="muted" style="font-size:11px;padding:2px">لا توجد دفعات متاحة لهذه الدورة.</p>`;
    }

    function renderStudentResults() {
        const container = $('#studentResults');
        if (!container) return;
        if (!state.studentQuery.trim()) {
            container.innerHTML = `<p class="muted" style="font-size:11px;padding:6px 2px">اكتب اسم الطالب أو رقم هاتفه للبحث، أو اختر «طالب جديد».</p>`;
            return;
        }
        if (!state.studentResults.length) {
            container.innerHTML = `<p class="muted" style="font-size:11px;padding:6px 2px">لا يوجد طالب مطابق. جرّب «طالب جديد».</p>`;
            return;
        }
        container.innerHTML = state.studentResults.map((student) => `
            <button class="student-result ${String(student.id) === String(state.selectedStudentId) ? 'is-active' : ''}" data-student="${student.id}" type="button">
                <span class="student-result__avatar">${escapeHtml(student.initials || initials(student.name))}</span>
                <span class="student-result__main"><b>${escapeHtml(student.name)}</b><small>${escapeHtml(student.phone)}</small></span>
                <span class="student-result__badge">${student.courses || 0} دورة</span>
            </button>`).join('');
    }

    function canStep1() {
        return state.regType === 'existing'
            ? Boolean(selectedStudent())
            : Boolean(state.newStudent.name.trim() && state.newStudent.phone.trim() && state.newStudent.gender);
    }

    function canStep2() {
        const batch = selectedBatch();
        return batchAvailable(batch) && (!courseRequiresAcademic() || academicComplete());
    }

    function canCreateRegistration() {
        return canStep1() && canStep2();
    }

    function updateMobileRegActions() {
        const next = $('#regNextBtn');
        if (!next) return;
        next.textContent = state.mobileStep === 1 ? 'متابعة للدورة' : state.mobileStep === 2 ? 'متابعة للملخص' : 'مراجعة الطلب';
        next.disabled = state.mobileStep === 1 ? !canStep1() : !canStep2();
    }

    function setMobileStep(step) {
        state.mobileStep = step;
        const view = $('#registerView');
        if (view) {
            view.classList.remove('reg-step-1', 'reg-step-2', 'reg-step-3');
            view.classList.add(`reg-step-${step}`);
        }
        $$('.mobile-steps span').forEach((el) => el.classList.toggle('is-active', Number(el.dataset.step) === step));
        const prev = $('#regPrevBtn');
        if (prev) prev.disabled = step === 1;
        updateMobileRegActions();
        if (step === 3) renderRegistrationSummary();
    }

    function renderRegistrationSummary() {
        const panel = $('#registrationSummary');
        if (!panel) return;
        const course = selectedCourse();
        const batch = selectedBatch();
        const student = selectedStudent();
        const name = state.regType === 'existing' ? (student?.name || '') : state.newStudent.name.trim();
        const phone = state.regType === 'existing' ? (student?.phone || '') : state.newStudent.phone.trim();
        const certFee = Number(batch?.certificateFee) || 0;
        const certSelected = certFee > 0 && state.certificateSelected;
        const total = (Number(batch?.price) || 0) + (certSelected ? certFee : 0);
        const academic = academicNames();
        const academicReady = !course.requiresAcademicDetails || academicComplete();
        const canCreate = canCreateRegistration();
        const badgeLabel = state.regType === 'existing'
            ? (student ? 'طالب موجود' : 'بانتظار الطالب')
            : (name && phone ? 'طالب جديد' : 'بيانات ناقصة');

        if (!course) {
            panel.innerHTML = `<div class="empty-summary"><h2>لا توجد دورة متاحة</h2><p>أضف دورة منشورة ودفعة مفتوحة قبل التسجيل.</p></div>`;
            return;
        }

        panel.innerHTML = `
            <div class="summary-scroll">
                <button class="mobile-back" id="regSummaryBackBtn" type="button">${icon('arrow-left')} رجوع للدورة</button>
                <div class="summary-head">
                    <div><p class="eyebrow">ملخص التسجيل</p><h2>${canCreate ? 'جاهز للإنشاء' : 'أكمل بيانات التسجيل'}</h2></div>
                    <span class="status-badge ${canCreate ? 'status-badge--queue' : 'status-badge--unpaid'}">${badgeLabel}</span>
                </div>

                <div class="student-card">
                    <span class="avatar">${escapeHtml(initials(name || '؟'))}</span>
                    <div class="student-card__main">
                        <h3>${escapeHtml(name || 'لم يتم اختيار طالب')}</h3>
                        <p>${phone ? `<span class="phone">${escapeHtml(phone)}</span>` : 'ابحث عن طالب أو أدخل بياناته السريعة'}</p>
                    </div>
                    <div class="student-card__meta"><span>الحالة</span><b>${state.regType === 'existing' ? (student ? 'موجود' : 'بانتظار') : (name && phone ? 'جديد' : 'ناقص')}</b></div>
                </div>

                <div class="course-preview">
                    <span class="course-preview__icon">${icon('receipt')}</span>
                    <div class="course-preview__main"><b>${escapeHtml(course.name)}</b><small>${escapeHtml(batch?.duration || course.meta || '')} · دفعة ${escapeHtml(batch?.code || '—')}</small></div>
                    <div class="course-preview__seats">${batch?.seats === null
                        ? '<b>بلا حد</b><span>لعدد الطلاب</span>'
                        : `<b>${batch?.seats ?? 0}</b><span>مقعد متاح</span>`}</div>
                </div>

                ${course.requiresAcademicDetails ? `<div class="academic-preview ${academicReady ? 'is-ready' : ''}">
                    <span class="course-preview__icon">${icon('award')}</span>
                    <div class="course-preview__main"><b>البيانات الجامعية</b><small>${academicReady ? [academic.university, academic.college, academic.specialization, academic.level].filter(Boolean).map(escapeHtml).join(' · ') : 'لم تكتمل بعد — اختر الجامعة والكلية والتخصص والمستوى'}</small></div>
                    <span class="status-badge ${academicReady ? 'status-badge--queue' : 'status-badge--unpaid'}">${academicReady ? 'مكتملة' : 'ناقصة'}</span>
                </div>` : ''}

                <div class="amount-board">
                    <div class="amount-board__row"><span>رسوم الدورة</span><b>${money(batch?.price || 0)} ${currency}</b></div>
                    ${certFee > 0 ? `<label class="amount-board__row reg-cert"><span><input type="checkbox" id="regCertificate" ${certSelected ? 'checked' : ''}> ${escapeHtml(batch?.certificateFeeName || 'رسوم الشهادة')}</span><b>${money(certFee)} ${currency}</b></label>` : ''}
                    <div class="amount-board__row"><span>الإعفاء / الخصم</span><b>0 ${currency}</b></div>
                    <div class="amount-board__row amount-board__row--due"><span>الإجمالي المطلوب</span><b>${money(total)} <small>${currency}</small></b></div>
                </div>

                <div class="pay-section">
                    <div class="section-label" style="padding:0"><span>طريقة الدفع</span><span class="muted">Alt + 1..4</span></div>
                    <div class="method-grid">
                        ${regMethodButton('cash', 'cash', 'نقد', 'Alt 1', state.regMethod)}
                        ${regMethodButton('bank', 'bank', 'تحويل', 'Alt 2', state.regMethod)}
                        ${regMethodButton('wallet', 'wallet', 'محفظة', 'Alt 3', state.regMethod)}
                        ${regMethodButton('card', 'card', 'بطاقة', 'Alt 4', state.regMethod)}
                    </div>
                    ${!canCreate ? `<div class="form-note" style="margin:2px 0 0">${icon('alert')} ${!canStep1()
                        ? (state.regType === 'existing' ? 'اختر طالبًا من نتائج البحث أولًا.' : 'أكمل الاسم والهاتف واختر الجنس.')
                        : courseRequiresAcademic() && !academicComplete()
                            ? 'أكمل البيانات الجامعية: الجامعة والكلية والتخصص والمستوى.'
                            : 'اختر دفعة متاحة للمتابعة.'}</div>` : ''}
                </div>

                <div class="summary-actions">
                    <button class="ghost-btn" id="sendToCashierBtn" type="button" ${canCreate ? '' : 'disabled'}>${icon('queue')} إنشاء وإرسال للكاشير</button>
                    <button class="primary-btn" id="createAndPayBtn" type="button" ${canCreate ? '' : 'disabled'}>${icon('check')} إنشاء ودفع الآن <kbd>F2</kbd></button>
                </div>
            </div>`;
        updateMobileRegActions();
    }

    function setRegType(type) {
        state.regType = type;
        $$('.switch-card').forEach((btn) => btn.classList.toggle('is-active', btn.dataset.studentType === type));
        const existing = $('#existingStudentPanel');
        const fresh = $('#newStudentPanel');
        if (existing) existing.hidden = type !== 'existing';
        if (fresh) fresh.hidden = type !== 'new';
        if (type === 'new') resetAcademic();
        else if (selectedStudent()) prefillAcademicFromStudent(selectedStudent());
        else resetAcademic();
        renderRegistrationSummary();
        updateMobileRegActions();
        setTimeout(() => (type === 'existing' ? $('#studentSearch') : $('#newName'))?.focus(), 50);
    }

    function ensureCourseAvailable() {
        const list = availableCourses();
        if (list.some((course) => String(course.courseId) === String(state.selectedCourseId))) return;
        const first = list[0];
        state.selectedCourseId = first ? first.courseId : null;
        state.selectedBatchId = (first?.batches || []).find(batchAvailable)?.batchId
            ?? first?.batches?.[0]?.batchId ?? null;
    }

    function selectStudent(id) {
        state.selectedStudentId = id;
        const student = state.studentResults.find((s) => String(s.id) === String(id));
        if (student) prefillAcademicFromStudent(student);
        ensureCourseAvailable();
        renderCourseResults();
        renderBatchStrip();
        renderStudentResults();
        renderRegistrationSummary();
        updateMobileRegActions();
    }

    function selectCourse(id) {
        state.selectedCourseId = id;
        rememberCourse(id);
        setCourseQuery('');
        $('#courseSearch')?.blur();
        const list = selectedCourse()?.batches || [];
        state.selectedBatchId = (list.find(batchAvailable) || list[0])?.batchId ?? null;
        state.certificateSelected = true;
        renderCourseResults();
        renderBatchStrip();
        if (courseRequiresAcademic() && state.regType === 'existing' && selectedStudent() && !academicComplete()) {
            prefillAcademicFromStudent(selectedStudent());
        } else {
            renderAcademicPanel();
        }
        renderRegistrationSummary();
        updateMobileRegActions();
    }

    function selectBatch(id) {
        state.selectedBatchId = id;
        state.certificateSelected = true;
        renderBatchStrip();
        renderRegistrationSummary();
        updateMobileRegActions();
    }

    function setRegMethod(method) {
        state.regMethod = method;
        $$('[data-reg-method]').forEach((btn) => btn.classList.toggle('is-active', btn.dataset.regMethod === method));
    }

    function setMode(mode) {
        if (mode === 'register' && !config.canRegister) {
            showToast('لا تملك صلاحية إنشاء طلبات الالتحاق', 'warn');
            return;
        }
        state.mode = mode;
        $$('.mode-tab[data-mode]').forEach((tab) => {
            const active = tab.dataset.mode === mode;
            tab.classList.toggle('is-active', active);
            tab.setAttribute('aria-selected', active ? 'true' : 'false');
        });
        $('#paymentsView')?.classList.toggle('is-active', mode === 'payments');
        $('#registerView')?.classList.toggle('is-active', mode === 'register');
        if (mode === 'register') {
            closePaymentSheet();
            renderCourseResults();
            renderBatchStrip();
            renderStudentResults();
            renderRegistrationSummary();
            setMobileStep(1);
        }
    }

    let studentSearchTimer = null;
    async function searchStudents(query) {
        state.studentQuery = query;
        if (query.trim().length < 2) {
            state.studentResults = [];
            state.selectedStudentId = null;
            renderStudentResults();
            renderRegistrationSummary();
            return;
        }
        try {
            const response = await fetch(`${config.studentSearchUrl}?q=${encodeURIComponent(query.trim())}`);
            if (!response.ok) throw new Error();
            state.studentResults = await response.json();
            if (!state.studentResults.some((s) => String(s.id) === String(state.selectedStudentId))) {
                state.selectedStudentId = null;
            }
            renderStudentResults();
            renderRegistrationSummary();
            updateMobileRegActions();
        } catch {
            state.studentResults = [];
            renderStudentResults();
            showToast('تعذر البحث عن الطلاب', 'error');
        }
    }

    function goPos(params) {
        const url = new URL(window.location.href);
        url.search = '';
        url.hash = '';
        Object.entries(params).forEach(([key, value]) => {
            if (value !== undefined && value !== null) url.searchParams.set(key, String(value));
        });
        window.location.href = url.toString();
    }

    async function reportRegistrationFailure(message, detailsUrl, source) {
        const url = detailsUrl || null;
        if (!url) {
            await Notify.alert(message, { title: 'تعذر إتمام التسجيل', danger: true });
            return;
        }
        const open = await Notify.confirm({
            title: 'تعذر إتمام التسجيل',
            text: message,
            confirmLabel: 'مراجعة الطلب',
            cancelLabel: 'إغلاق',
            danger: true
        });
        if (open && !window.openOriginApplicationReview?.(url, source)) window.location.href = url;
        if (!open) source?.focus({ preventScroll: true });
    }

    function registrationBlockReason() {
        if (state.regType === 'existing' && !selectedStudent()) return 'اختر طالبًا من نتائج البحث أولاً.';
        if (state.regType === 'new') {
            if (!state.newStudent.name.trim()) return 'أدخل الاسم بالعربية للطالب الجديد.';
            if (!state.newStudent.phone.trim()) return 'أدخل رقم هاتف الطالب.';
            if (!state.newStudent.gender) return 'حدّد جنس الطالب (ذكر / أنثى).';
        }
        const batch = selectedBatch();
        if (!batch) return 'اختر دورة ودفعة متاحة قبل إنشاء التسجيل.';
        if (!batchAvailable(batch)) return 'الدفعة المختارة ممتلئة. اختر دفعة أخرى.';
        if (courseRequiresAcademic() && !academicComplete()) {
            return 'هذه الدورة تتطلب البيانات الجامعية: أكمل الجامعة والكلية والتخصص والمستوى.';
        }
        return 'أكمل بيانات الطالب واختر دفعة متاحة.';
    }

    async function createRegistration(payNow) {
        const batch = selectedBatch();
        if (!canCreateRegistration() || !batch) {
            showToast(registrationBlockReason(), 'warn');
            return;
        }

        const buttons = [$('#sendToCashierBtn'), $('#createAndPayBtn')];
        buttons.forEach((btn) => { if (btn) btn.disabled = true; });
        const activeButton = () => $(payNow ? '#createAndPayBtn' : '#sendToCashierBtn');
        const activeBtn = activeButton();
        if (activeBtn) activeBtn.innerHTML = `${icon('clock')} جارٍ الإنشاء...`;

        const form = new FormData();
        const token = $('#posPayForm input[name="__RequestVerificationToken"]')?.value;
        if (token) form.append('__RequestVerificationToken', token);
        if (state.regType === 'existing') {
            form.append('StudentId', state.selectedStudentId);
        } else {
            form.append('FullNameArabic', state.newStudent.name.trim());
            form.append('Phone', state.newStudent.phone.trim());
            form.append('Gender', state.newStudent.gender);
            form.append('Email', state.newStudent.email.trim());
        }
        form.append('BatchId', batch.batchId);
        if (courseRequiresAcademic()) {
            form.append('UniversityId', state.academic.universityId);
            form.append('CollegeId', state.academic.collegeId);
            form.append('AcademicSpecializationId', state.academic.specializationId);
            form.append('AcademicLevelOptionId', state.academic.levelId);
        }
        form.append('CertificateFeeSelected', state.certificateSelected && Number(batch.certificateFee) > 0 ? 'true' : 'false');
        form.append('PayNow', payNow ? 'true' : 'false');

        try {
            const response = await fetch(config.createRegistrationUrl, { method: 'POST', body: form });
            const data = await response.json().catch(() => ({}));
            if (!response.ok) {
                buttons.forEach((btn) => { if (btn) btn.disabled = false; });
                renderRegistrationSummary();
                await reportRegistrationFailure(data.error || 'تعذر إنشاء التسجيل. راجع البيانات وحاول مرة أخرى.', data.detailsUrl, activeButton());
                return;
            }
            showToast(data.message || 'تم إنشاء الطلب');
            if (courseRequiresAcademic() && academicComplete()) writeStore(academicDefaultsKey(), { ...state.academic });
            if (data.transferred) {
                const student = selectedStudent();
                if (student) {
                    student.enrolledCourseIds = [...new Set([...(student.enrolledCourseIds || []), Number(state.selectedCourseId)])];
                    student.courses = (student.courses || 0) + 1;
                }
                ensureCourseAvailable();
                renderCourseResults();
                renderBatchStrip();
                renderStudentResults();
                renderRegistrationSummary();
                if (payNow && data.invoiceId) setTimeout(() => goPos({ invoiceId: data.invoiceId }), 600);
                return;
            }
            if (data.review) {
                buttons.forEach(btn => { if (btn) btn.disabled = false; });
                renderRegistrationSummary();
                if (data.detailsUrl && !window.openOriginApplicationReview?.(data.detailsUrl, activeButton())) {
                    window.location.href = data.detailsUrl;
                }
                return;
            }
            const delay = payNow && data.invoiceId ? 450 : 900;
            setTimeout(() => {
                if (payNow && data.invoiceId) goPos({ invoiceId: data.invoiceId });
                else if (config.canPay) goPos({ created: data.applicationNumber || '1' });
                else renderRegistrationSummary();
            }, delay);
        } catch {
            showToast('تعذر الاتصال بالخادم. تحقّق من الشبكة ثم أعد المحاولة.', 'error');
            buttons.forEach((btn) => { if (btn) btn.disabled = false; });
            renderRegistrationSummary();
        }
    }

    function visibleInvoices() {
        const q = state.search.trim().toLowerCase();
        return invoices.filter((inv) => {
            const status = statusOf(inv);
            if (state.filter === 'partial' && status !== 'partial') return false;
            if (state.filter === 'today' && !inv.today) return false;
            if (!q) return true;
            return [inv.id, inv.number, inv.student, inv.studentEnglish, inv.phone, inv.course, inv.batch]
                .join(' ').toLowerCase().includes(q);
        });
    }

    function renderResults() {
        const list = visibleInvoices();
        const container = $('#invoiceResults');
        const count = $('#resultCount');
        if (count) count.textContent = `${list.length} ${list.length === 1 ? 'فاتورة' : 'فواتير'}`;
        if (!list.length) {
            container.innerHTML = `
                <div class="empty-summary" style="padding:20px 8px">
                    <div class="empty-visual" style="width:76px;height:76px;margin-bottom:10px">
                        <div class="empty-visual__ring"></div><div class="empty-visual__ring"></div>
                        <div class="empty-visual__core">${icon('search')}</div>
                    </div>
                    <h2 style="font-size:16px">لا توجد نتائج</h2>
                    <p>جرّب رقم فاتورة أو هاتفًا آخر، أو غيّر الفلتر.</p>
                </div>`;
            return;
        }
        container.innerHTML = list.map((inv) => {
            const status = statusOf(inv);
            return `
                <button class="result-card ${String(inv.id) === String(state.selectedInvoiceId) ? 'is-selected' : ''}" data-invoice="${escapeHtml(inv.id)}" type="button">
                    <span class="result-card__mark">${escapeHtml(inv.initials || initials(inv.student))}</span>
                    <span class="result-card__main">
                        <h4>${escapeHtml(inv.student)}</h4>
                        <p>${escapeHtml(inv.course)} · ${escapeHtml(inv.batch)} · <span class="phone">${escapeHtml(inv.phone)}</span></p>
                    </span>
                    <span class="result-card__side">
                        <span class="result-card__amount">${money(remaining(inv))} <small>${currency}</small></span>
                        ${identityPending(inv)
                            ? `<span class="status-badge status-badge--identity">هوية غير مؤكدة</span>`
                            : `<span class="status-badge ${statusClass(status)}">${statusLabel(status)}</span>`}
                    </span>
                </button>`;
        }).join('');
    }

    function renderQueue() {
        const allQueue = invoices.filter((i) => i.queue && statusOf(i) !== 'paid');
        const queue = allQueue.slice(0, 3);
        const row = (inv) => `
            <button class="queue-row" data-invoice="${escapeHtml(inv.id)}" type="button">
                <span class="queue-row__ticket">${escapeHtml(inv.number || '')}</span>
                <span class="queue-row__main"><b>${escapeHtml(inv.student)}</b><small>${escapeHtml(inv.course)} · ${escapeHtml(inv.wait || 'بانتظار الدفع')}${identityPending(inv) ? ' · هوية غير مؤكدة' : ''}</small></span>
                <span class="queue-row__amount">${money(remaining(inv))} <small>${currency}</small></span>
            </button>`;
        const count = $('#queueCount');
        if (count) count.textContent = allQueue.length;
        const card = $('#queueCard');
        if (card) card.hidden = allQueue.length === 0;
        const list = $('#queueList');
        if (list) list.innerHTML = queue.map(row).join('');
        const mobileList = $('#mobileQueueList');
        if (mobileList) mobileList.innerHTML = allQueue.map(row).join('');
    }

    function updateCounts() {
        const open = invoices.filter((i) => statusOf(i) !== 'paid').length;
        const partial = invoices.filter((i) => statusOf(i) === 'partial').length;
        const today = invoices.filter((i) => i.today).length;
        const openEl = $('#openCount');
        if (openEl) openEl.textContent = open;
        const filterOpen = $('#filterOpenCount');
        if (filterOpen) filterOpen.textContent = open;
        const partialChip = $('.chip[data-filter="partial"] span');
        if (partialChip) partialChip.textContent = partial;
        const todayChip = $('.chip[data-filter="today"] span');
        if (todayChip) todayChip.textContent = today;
    }

    function renderPaymentSummary() {
        const inv = selectedInvoice();
        const panel = $('#paymentSummary');
        if (!inv) {
            const open = invoices.filter((i) => statusOf(i) !== 'paid');
            const due = open.reduce((sum, i) => sum + remaining(i), 0);
            const paidToday = Number(config.todayCollected) || 0;
            panel.innerHTML = `
                <div class="empty-summary">
                    <div class="empty-visual">
                        <div class="empty-visual__ring"></div>
                        <div class="empty-visual__ring"></div>
                        <div class="empty-visual__core">${icon('receipt')}</div>
                    </div>
                    <h2>اختر فاتورة للبدء</h2>
                    <p>ابحث في اليمين، أو اختر من طابور التحصيل. سيظهر هنا الملخص ولوحة الدفع.</p>
                    <div class="empty-stats">
                        <div class="empty-stat"><b>${open.length}</b><span>فاتورة مفتوحة</span></div>
                        <div class="empty-stat"><b>${money(due)}</b><span>إجمالي مستحق</span></div>
                        <div class="empty-stat"><b>${money(paidToday)}</b><span>محصّل اليوم</span></div>
                    </div>
                </div>`;
            return;
        }

        if (identityPending(inv)) {
            panel.innerHTML = `
                <div class="summary-scroll identity-gate">
                    <button class="mobile-back" id="paymentBackBtn" type="button">${icon('arrow-left')} رجوع للبحث</button>
                    <div class="identity-gate__hero">
                        <span class="identity-gate__icon">${icon('shield')}</span>
                        <div>
                            <p class="eyebrow">تحقق الهوية مطلوب</p>
                            <h2>الطلب غير مرتبط بهوية مؤكدة</h2>
                            <p>لن يصدر إيصال نهائي قبل حل الهوية. راجع الطلب ثم عُد للتحصيل.</p>
                        </div>
                    </div>
                    <div class="identity-submitted">
                        <div><span>اسم مقدم الطلب</span><b>${escapeHtml(inv.student)}</b></div>
                        <div><span>رقم الهاتف</span><b class="phone">${escapeHtml(inv.phone)}</b></div>
                        <div><span>رقم الطلب</span><b>${escapeHtml(inv.number || inv.id)}</b></div>
                        <div><span>الدورة / الدفعة</span><b>${escapeHtml(inv.course)} · ${escapeHtml(inv.batch)}</b></div>
                    </div>
                    <div class="identity-actions">
                        <a class="primary-btn" href="${escapeHtml(config.identityUrl || '/IdentityReview/Quick')}">${icon('check')} مراجعة الهوية والتحصيل</a>
                    </div>
                    <p class="identity-note">${icon('shield')} لا يوجد رفض تلقائي. كل إجراء يُسجَّل في سجل التدقيق.</p>
                </div>`;
            return;
        }

        const status = statusOf(inv);
        const due = remaining(inv);
        panel.innerHTML = `
            <div class="summary-scroll">
                <button class="mobile-back" id="paymentBackBtn" type="button">${icon('arrow-left')} رجوع للبحث</button>
                <div class="summary-head">
                    <div><p class="eyebrow">الخطوة 2</p><h2>ملخص التحصيل</h2></div>
                    <span class="status-badge ${statusClass(status)}">${statusLabel(status)}</span>
                </div>

                <div class="student-card">
                    <span class="avatar">${escapeHtml(inv.initials || initials(inv.student))}</span>
                    <div class="student-card__main">
                        <h3>${escapeHtml(inv.student)}</h3>
                        <p>${escapeHtml(inv.course)} · ${escapeHtml(inv.batch)}<br><span class="phone">${escapeHtml(inv.phone)}</span> · ${escapeHtml(inv.number || inv.id)}</p>
                    </div>
                    <div class="student-card__meta"><span>الاستحقاق</span><b>${escapeHtml(inv.dueLabel)}</b></div>
                </div>

                <div class="amount-board">
                    <div class="amount-board__row"><span>إجمالي الفاتورة</span><b>${money(inv.total)} ${currency}</b></div>
                    <div class="amount-board__row amount-board__row--paid"><span>المدفوع سابقًا</span><b>${money(inv.paid)} ${currency}</b></div>
                    <div class="amount-board__row amount-board__row--due"><span>المتبقي</span><b>${money(due)} <small>${currency}</small></b></div>
                </div>

                <div class="pay-section">
                    <div class="section-label" style="padding:0"><span>طريقة الدفع</span><span class="muted">Alt + 1..4</span></div>
                    <div class="method-grid">
                        ${methodButton('cash', 'cash', 'نقد', 'Alt 1', state.method)}
                        ${methodButton('bank', 'bank', 'تحويل', 'Alt 2', state.method)}
                        ${methodButton('wallet', 'wallet', 'محفظة', 'Alt 3', state.method)}
                        ${methodButton('card', 'card', 'بطاقة', 'Alt 4', state.method)}
                    </div>

                    <div class="pay-inputs">
                        <label class="money-field"><span>المبلغ المحصل</span><div class="money-input"><input id="amountInput" type="number" min="0" step="1" value="${due}" inputmode="numeric" aria-label="المبلغ المحصل"><span>${currency}</span></div></label>
                    </div>

                    <label class="notes-field">
                        <span>ملاحظة اختيارية</span>
                        <input id="notesInput" type="text" value="${escapeHtml(state.notes)}" placeholder="مثال: دفعة أولى — تُطبع على الإيصال" aria-label="ملاحظة اختيارية">
                    </label>
                </div>

                <div class="pay-footer">
                    <div class="pay-footer__hint">${icon('shield')} الدفع يُسجَّل باسمك ويظهر في سجل التدقيق. لا يمكن تجاوز المتبقي.</div>
                    <button class="primary-btn primary-btn--pay" id="payBtn" type="button">${icon('check')} تأكيد الدفع وطباعة الإيصال <kbd>F2</kbd></button>
                </div>
            </div>`;
        updatePaymentComputed();
    }

    function methodButton(id, iconName, label, key, active) {
        return `<button class="method ${active === id ? 'is-active' : ''}" data-method="${id}" type="button">${icon(iconName)}<span>${label}</span><kbd>${key}</kbd></button>`;
    }

    function updatePaymentComputed() {
        const inv = selectedInvoice();
        if (!inv) return;
        const due = remaining(inv);
        const amountInput = $('#amountInput');
        const amount = amountInput ? Number(amountInput.value) || 0 : 0;
        const payBtn = $('#payBtn');
        if (payBtn) payBtn.disabled = !config.canManage || !(amount > 0 && amount <= due);
        if (amountInput) amountInput.style.borderColor = amount > due ? 'var(--red)' : '';
    }

    function selectInvoice(id) {
        const inv = invoices.find((i) => String(i.id) === String(id));
        if (!inv || statusOf(inv) === 'paid') {
            if (inv) showToast('هذه الفاتورة مدفوعة بالكامل', 'warn');
            return;
        }
        if (isMobile() && !$('#queueSheet').hidden) {
            $('#queueSheet').hidden = true;
            const queueIndex = mobileStack.lastIndexOf('queue');
            if (queueIndex >= 0) mobileStack.splice(queueIndex, 1);
        }
        state.selectedInvoiceId = inv.id;
        state.method = 'cash';
        state.notes = '';
        renderResults();
        renderQueue();
        renderPaymentSummary();
        if (isMobile()) pushMobileLayer('payment');
        setTimeout(() => {
            const amountInput = $('#amountInput');
            if (amountInput) { amountInput.focus(); amountInput.select(); }
        }, 60);
    }

    function setMethod(method) {
        if (!selectedInvoice()) return;
        state.method = method;
        $$('[data-method]').forEach((btn) => btn.classList.toggle('is-active', btn.dataset.method === method));
    }

    function pay() {
        const inv = selectedInvoice();
        if (!inv || !config.canManage) return;
        const amount = Number($('#amountInput')?.value) || 0;
        const due = remaining(inv);
        if (amount <= 0 || amount > due) {
            showToast('أدخل مبلغًا صحيحًا لا يتجاوز المتبقي', 'error');
            return;
        }

        const payBtn = $('#payBtn');
        if (payBtn) { payBtn.disabled = true; payBtn.innerHTML = `${icon('clock')} جارٍ تسجيل الدفعة...`; }

        $('#posInvoiceId').value = inv.id;
        $('#posAmount').value = amount;
        $('#posMethod').value = methodValue(state.method);
        $('#posNotes').value = state.notes.trim();
        $('#posPayForm').submit();
    }

    async function postIdentityAction(url, payload) {
        const form = new FormData();
        const token = $('#posPayForm input[name="__RequestVerificationToken"]')?.value;
        if (token) form.append('__RequestVerificationToken', token);
        Object.entries(payload).forEach(([key, value]) => {
            if (value !== undefined && value !== null) form.append(key, String(value));
        });
        const response = await fetch(url, { method: 'POST', body: form });
        const data = await response.json().catch(() => ({}));
        if (!response.ok || data.ok === false) {
            showToast(data.error || 'تعذر تنفيذ الإجراء على الطلب', 'error');
            return false;
        }
        showToast(data.message || 'تم تنفيذ الإجراء');
        return true;
    }

    function openIdentityDrawer(applicationId) {
        const template = document.getElementById(`identityTemplate-${applicationId}`);
        const drawer = $('#identityDrawer');
        const body = $('#identityDrawerBody');
        if (!template || !drawer || !body) return;
        body.replaceChildren(template.content.cloneNode(true));
        const card = body.querySelector('.identity-card');
        const title = $('#identityDrawerTitle');
        if (title) title.textContent = card?.dataset.identityName || 'تفاصيل الطلب';
        drawer.hidden = false;
        requestAnimationFrame(() => drawer.classList.add('is-open'));
        document.body.classList.add('identity-drawer-open');
        drawer.querySelector('.identity-drawer__close')?.focus();
    }

    function closeIdentityDrawer() {
        const drawer = $('#identityDrawer');
        if (!drawer || drawer.hidden) return;
        drawer.classList.remove('is-open');
        document.body.classList.remove('identity-drawer-open');
        setTimeout(() => {
            if (!drawer.classList.contains('is-open')) {
                drawer.hidden = true;
                $('#identityDrawerBody')?.replaceChildren();
            }
        }, 180);
    }

    function decrementIdentityCount() {
        const countEl = $('#identityCount');
        if (!countEl) return;
        const count = Math.max(0, Number(countEl.textContent) - 1);
        countEl.textContent = count;
        const loadedEl = $('#identityLoadedCount');
        if (loadedEl) loadedEl.textContent = Math.max(0, Number(loadedEl.textContent) - 1);
        const totalEl = $('#identityTotalCount');
        if (totalEl) totalEl.textContent = count;
        if (count === 0) {
            $('#identityChip')?.remove();
            $('#identityQueue')?.remove();
            return;
        }
        const empty = $('#identityEmpty');
        if (empty) empty.hidden = $$('#identityQueue .identity-row').length > 0;
    }

    function removeIdentityApplication(applicationId) {
        document.querySelector(`.identity-row[data-identity-open="${applicationId}"]`)?.remove();
        document.getElementById(`identityTemplate-${applicationId}`)?.remove();
        closeIdentityDrawer();
        decrementIdentityCount();
    }

    async function runIdentityAction(button, card, url, payload, removeCard) {
        const original = button.innerHTML;
        const applicationId = card.dataset.application;
        button.disabled = true;
        button.innerHTML = `${icon('clock')} جارٍ...`;
        const ok = await postIdentityAction(url, payload);
        if (!ok) {
            button.disabled = false;
            button.innerHTML = original;
            return;
        }
        if (removeCard) removeIdentityApplication(applicationId);
    }

    function showToast(message, type = 'success') {
        const kind = type === 'error' ? 'danger' : type === 'warn' ? 'warning' : 'success';
        Notify.toast(message, kind);
    }

    document.addEventListener('DOMContentLoaded', () => {
        const searchInput = $('#invoiceSearch');
        if (searchInput && config.initialSearch) searchInput.value = config.initialSearch;
        const activeChip = $(`.chip[data-filter="${state.filter}"]`);
        if (activeChip) {
            $$('.chip').forEach((chip) => chip.classList.toggle('is-active', chip === activeChip));
        }

        updateCounts();
        renderResults();
        renderQueue();
        renderPaymentSummary();
        renderCourseResults();
        renderBatchStrip();
        renderAcademicPanel();
        renderStudentResults();
        renderRegistrationSummary();
        setMobileStep(1);

        searchInput?.addEventListener('input', (e) => {
            state.search = e.target.value;
            renderResults();
        });
        searchInput?.addEventListener('keydown', (e) => {
            if (e.key === 'Enter') {
                e.preventDefault();
                const first = visibleInvoices()[0];
                if (first) selectInvoice(first.id);
            }
        });

        $$('.chip[data-filter]').forEach((chip) => chip.addEventListener('click', () => {
            state.filter = chip.dataset.filter;
            $$('.chip[data-filter]').forEach((c) => c.classList.toggle('is-active', c === chip));
            renderResults();
        }));

        $$('.mode-tab[data-mode]').forEach((tab) => tab.addEventListener('click', () => setMode(tab.dataset.mode)));
        $$('.switch-card').forEach((btn) => btn.addEventListener('click', () => setRegType(btn.dataset.studentType)));

        $('#courseResults')?.addEventListener('click', (e) => {
            const row = e.target.closest('[data-course]');
            if (row) selectCourse(row.dataset.course);
        });
        $('#courseSearch')?.addEventListener('input', (e) => setCourseQuery(e.target.value));
        $('#courseSearchClear')?.addEventListener('click', () => {
            const input = $('#courseSearch');
            if (input) { input.value = ''; input.focus(); }
            setCourseQuery('');
        });
        $('#courseSearch')?.addEventListener('keydown', (e) => {
            const { items } = filteredCourses();
            if (!items.length) return;
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                const step = e.key === 'ArrowDown' ? 1 : -1;
                state.courseActiveIndex = (state.courseActiveIndex + step + items.length) % items.length;
                renderCourseResults();
                $(`#courseResults [data-index="${state.courseActiveIndex}"]`)?.scrollIntoView({ block: 'nearest' });
                return;
            }
            if (e.key === 'Enter') {
                e.preventDefault();
                const course = items[state.courseActiveIndex] || items[0];
                if (course) selectCourse(course.courseId);
                return;
            }
            if (e.key === 'Escape') {
                e.stopPropagation();
                const input = $('#courseSearch');
                if (input) input.value = '';
                setCourseQuery('');
            }
        });
        $('#batchStrip')?.addEventListener('click', (e) => {
            const chip = e.target.closest('[data-batch]');
            if (chip) selectBatch(chip.dataset.batch);
        });
        $('#studentResults')?.addEventListener('click', (e) => {
            const row = e.target.closest('[data-student]');
            if (row) selectStudent(row.dataset.student);
        });
        $('#studentSearch')?.addEventListener('input', (e) => {
            state.studentQuery = e.target.value;
            renderStudentResults();
            clearTimeout(studentSearchTimer);
            studentSearchTimer = setTimeout(() => searchStudents(e.target.value), 250);
        });
        const bindNewStudent = (id, key, eventName = 'input') => {
            $(`#${id}`)?.addEventListener(eventName, (e) => {
                state.newStudent[key] = e.target.value;
                renderRegistrationSummary();
                updateMobileRegActions();
            });
        };
        bindNewStudent('newName', 'name');
        bindNewStudent('newPhone', 'phone');
        bindNewStudent('newEmail', 'email');
        $$('input[name="newGender"]').forEach((input) => input.addEventListener('change', (e) => {
            state.newStudent.gender = e.target.value;
            renderRegistrationSummary();
            updateMobileRegActions();
        }));
        $('#academicUniversity')?.addEventListener('change', (e) => setAcademic('universityId', e.target.value));
        $('#academicCollege')?.addEventListener('change', (e) => setAcademic('collegeId', e.target.value));
        $('#academicSpecialization')?.addEventListener('change', (e) => setAcademic('specializationId', e.target.value));
        $('#academicLevel')?.addEventListener('change', (e) => setAcademic('levelId', e.target.value));

        $('#regNextBtn')?.addEventListener('click', () => {
            if (state.mobileStep < 3) setMobileStep(state.mobileStep + 1);
        });
        $('#regPrevBtn')?.addEventListener('click', () => {
            if (state.mobileStep > 1) setMobileStep(state.mobileStep - 1);
        });
        $('#regBackBtn')?.addEventListener('click', () => setMode('payments'));

        $('#registrationSummary')?.addEventListener('click', (e) => {
            if (e.target.closest('#regSummaryBackBtn')) { setMobileStep(2); return; }
            const method = e.target.closest('[data-reg-method]');
            if (method) { setRegMethod(method.dataset.regMethod); return; }
            if (e.target.closest('#sendToCashierBtn')) { createRegistration(false); return; }
            if (e.target.closest('#createAndPayBtn')) { createRegistration(true); }
        });
        $('#registrationSummary')?.addEventListener('change', (e) => {
            if (e.target.id === 'regCertificate') {
                state.certificateSelected = e.target.checked;
                renderRegistrationSummary();
            }
        });

        document.addEventListener('click', async (e) => {
            const opener = e.target.closest('[data-identity-open]');
            if (opener) {
                e.preventDefault();
                openIdentityDrawer(opener.dataset.identityOpen);
                return;
            }
            if (e.target.closest('[data-identity-close]')) {
                closeIdentityDrawer();
                return;
            }
            const button = e.target.closest('[data-identity-action]');
            const card = e.target.closest('.identity-card');
            if (!button || !card) return;
            const action = button.dataset.identityAction;
            const id = card.dataset.application;
            const name = card.dataset.identityName || '';

            if (action === 'link') {
                if (!confirm(`ربط طلب «${name}» بالطالب المحدد؟\nتأكد من التحقق من رقم الهاتف مع المتقدم قبل المتابعة.`)) return;
                await runIdentityAction(button, card, config.identityLinkUrl, {
                    id,
                    studentId: button.dataset.studentId,
                    phoneVerified: 'true'
                }, true);
            } else if (action === 'create') {
                if (!confirm(`إنشاء ملف طالب جديد من بيانات «${name}»؟\nسيتم اعتماد التحقق من الهاتف.`)) return;
                await runIdentityAction(button, card, config.identityCreateUrl, {
                    id,
                    phoneVerified: 'true'
                }, true);
            } else if (action === 'confirm-phone') {
                if (!confirm(`تأكيد التحقق من رقم هاتف «${name}»؟`)) return;
                const ok = await postIdentityAction(config.identityConfirmPhoneUrl, { id });
                if (ok) {
                    const badge = card.querySelector('.identity-card__head .status-badge');
                    if (badge) {
                        badge.textContent = 'هاتف مؤكد';
                        badge.classList.remove('status-badge--unpaid');
                        badge.classList.add('status-badge--queue');
                    }
                    const rowBadge = document.querySelector(`.identity-row[data-identity-open="${id}"] .identity-row__badge--phone`);
                    if (rowBadge) rowBadge.textContent = 'هاتف مؤكد';
                    button.remove();
                }
            } else if (action === 'delete') {
                if (!confirm(`حذف طلب «${name}» ونقله إلى المهملات؟`)) return;
                await runIdentityAction(button, card, config.identityDeleteUrl, {
                    id,
                    reason: 'حذف سريع من POS — تعارض أو تكرار بيانات'
                }, true);
            }
        });

        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape') closeIdentityDrawer();
        });

        $('#invoiceResults')?.addEventListener('click', (e) => {
            const card = e.target.closest('[data-invoice]');
            if (card) selectInvoice(card.dataset.invoice);
        });
        $('#queueList')?.addEventListener('click', (e) => {
            const row = e.target.closest('[data-invoice]');
            if (row) selectInvoice(row.dataset.invoice);
        });
        $('#mobileQueueList')?.addEventListener('click', (e) => {
            const row = e.target.closest('[data-invoice]');
            if (row) selectInvoice(row.dataset.invoice);
        });
        $('#nextQueueBtn')?.addEventListener('click', () => {
            const first = invoices.find((i) => i.queue && statusOf(i) !== 'paid');
            if (first) selectInvoice(first.id);
            else showToast('لا توجد طلبات في الطابور', 'warn');
        });
        $('#queueToggle')?.addEventListener('click', () => {
            if (isMobile()) {
                pushMobileLayer('queue');
                return;
            }
            const card = $('#queueCard');
            if (card) {
                card.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
                card.animate([{ boxShadow: '0 0 0 0 rgba(15,118,110,.35)' }, { boxShadow: '0 0 0 10px rgba(15,118,110,0)' }], { duration: 900 });
            }
        });
        $('#paymentSummary')?.addEventListener('click', (e) => {
            if (e.target.closest('#paymentBackBtn')) { closePaymentSheet(); return; }
            const method = e.target.closest('[data-method]');
            if (method) setMethod(method.dataset.method);
            if (e.target.closest('#payBtn')) pay();
        });
        $('#paymentSummary')?.addEventListener('input', (e) => {
            if (e.target.id === 'amountInput') updatePaymentComputed();
            if (e.target.id === 'notesInput') state.notes = e.target.value;
        });

        $$('[data-close-sheet]').forEach((el) => el.addEventListener('click', () => {
            if (mobileStack.length) history.back();
        }));
        $('#paymentBackdrop')?.addEventListener('click', () => closePaymentSheet());

        $('#fullscreenBtn')?.addEventListener('click', async () => {
            try {
                if (!document.fullscreenElement) await document.documentElement.requestFullscreen();
                else await document.exitFullscreen();
            } catch {
                showToast('تعذر تفعيل ملء الشاشة', 'warn');
            }
        });

        document.addEventListener('keydown', (e) => {
            if (e.key === 'F2') {
                e.preventDefault();
                if (state.selectedInvoiceId) $('#payBtn')?.click();
                else searchInput?.focus();
            }
            if (e.key === 'F4') {
                e.preventDefault();
                if (state.selectedInvoiceId) $('#payBtn')?.click();
            }
            if (e.key === 'F3') {
                e.preventDefault();
                if (config.canRegister) setMode('register');
                else if (config.newApplicationUrl) window.location.href = config.newApplicationUrl;
            }
            if (e.key === 'Escape') {
                if (!$('#queueSheet').hidden) {
                    $('#queueSheet').hidden = true;
                    return;
                }
                if (searchInput) {
                    searchInput.value = '';
                    state.search = '';
                    renderResults();
                    searchInput.focus();
                }
            }
            if (e.altKey && ['1', '2', '3', '4'].includes(e.key)) {
                e.preventDefault();
                setMethod(['cash', 'bank', 'wallet', 'card'][Number(e.key) - 1]);
            }
        });

        const params = new URLSearchParams(window.location.search);
        const autoInvoiceId = params.get('invoiceId');
        const createdNumber = params.get('created');
        if (autoInvoiceId) {
            const clean = new URL(window.location.href);
            clean.search = '';
            window.history.replaceState({}, '', clean.toString());
            selectInvoice(autoInvoiceId);
        } else if (createdNumber) {
            setMode('payments');
            showToast(`تم إنشاء الطلب ${createdNumber} وإضافته لطابور التحصيل`);
            const clean = new URL(window.location.href);
            clean.search = '';
            window.history.replaceState({}, '', clean.toString());
        }

        // Deep link: /Pos?mode=register&studentId=12&courseId=7&batchId=3
        if (config.initialStudent) {
            state.regType = 'existing';
            state.studentResults = [config.initialStudent];
            state.selectedStudentId = config.initialStudent.id;
            state.studentQuery = config.initialStudent.name || '';
            const searchBox = $('#studentSearch');
            if (searchBox) searchBox.value = state.studentQuery;
            prefillAcademicFromStudent(config.initialStudent);
        }
        if (config.initialCourseId) state.selectedCourseId = config.initialCourseId;
        if (config.initialBatchId) state.selectedBatchId = config.initialBatchId;
        ensureCourseAvailable();
        applyAcademicDefaults();
        renderAcademicPanel();
        renderCourseResults();
        renderBatchStrip();
        renderStudentResults();
        renderRegistrationSummary();

        if (config.registerMode || !config.canPay) {
            setMode('register');
            if (config.initialStudent && isMobile()) setMobileStep(2);
        }

        window.addEventListener('popstate', () => {
            const layer = mobileStack.pop();
            if (layer) applyMobileLayer(layer, false);
        });
    });
})();
