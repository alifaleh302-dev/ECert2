(() => {
  "use strict";

  /* ---------------- mock data (mirrors the live POS payload) ---------------- */
  const COURSES = [
    { id: 1, name: "التمريض المنزلي", meta: "31 يومًا", price: 500, requiresAcademic: true,
      batches: [{ id: 1, code: "2026-001", name: "الدفعة الأولى", seats: 19, duration: "31 يومًا" }] },
    { id: 2, name: "تطوير تطبيقات الويب", meta: "47 يومًا", price: 800, requiresAcademic: false,
      batches: [{ id: 2, code: "2026-002", name: "الدفعة الأولى", seats: 30, duration: "47 يومًا" }] },
    { id: 3, name: "القيادة الإدارية الفعالة", meta: "22 يومًا", price: 1200, requiresAcademic: false,
      batches: [{ id: 3, code: "2026-003", name: "الدفعة الأولى", seats: 15, duration: "22 يومًا" }] }
  ];

  const STUDENTS = [
    { id: 11, name: "حمود علي", phone: "+9677779722496", enrolled: [2] },
    { id: 12, name: "سارة أحمد", phone: "+967733110022", enrolled: [] }
  ];

  const CATALOG = {
    universities: [{ id: 1, name: "جامعة صنعاء" }, { id: 2, name: "جامعة العلوم والتكنولوجيا" }],
    colleges: [
      { id: 1, universityId: 1, name: "كلية الهندسة" },
      { id: 2, universityId: 1, name: "كلية الطب" },
      { id: 3, universityId: 2, name: "كلية الحاسوب" }
    ],
    specializations: [
      { id: 1, collegeId: 1, name: "هندسة مدنية" },
      { id: 2, collegeId: 1, name: "هندسة معمارية" },
      { id: 3, collegeId: 2, name: "طب بشري" },
      { id: 4, collegeId: 3, name: "علوم حاسوب" }
    ],
    levels: [
      { id: 1, specializationId: 1, name: "المستوى الأول" },
      { id: 2, specializationId: 1, name: "المستوى الثاني" },
      { id: 3, specializationId: 3, name: "المستوى الثالث" },
      { id: 4, specializationId: 4, name: "المستوى الرابع" }
    ]
  };

  const METHODS = [
    { id: "cash", label: "نقد", icon: "wallet" },
    { id: "transfer", label: "تحويل", icon: "bank" },
    { id: "wallet", label: "محفظة", icon: "phone" },
    { id: "card", label: "بطاقة", icon: "card" }
  ];

  /* ---------------- state ---------------- */
  const state = {
    design: "b",
    viewport: "desktop",
    regType: "existing",
    studentQuery: "",
    studentId: null,
    newStudent: { name: "", phone: "", gender: "", email: "" },
    courseQuery: "",
    courseId: 1,
    batchId: 1,
    academic: { universityId: "", collegeId: "", specializationId: "", levelId: "" },
    method: "cash",
    openSection: "student",
    focusId: null
  };

  /* ---------------- selectors ---------------- */
  const course = () => COURSES.find((c) => c.id === state.courseId) || null;
  const batch = () => course()?.batches.find((b) => b.id === state.batchId) || null;
  const student = () => STUDENTS.find((s) => s.id === state.studentId) || null;
  const academicRequired = () => course()?.requiresAcademic === true;
  const academicComplete = () => ["universityId", "collegeId", "specializationId", "levelId"].every((k) => state.academic[k]);
  const studentReady = () => state.regType === "existing"
    ? Boolean(state.studentId)
    : Boolean(state.newStudent.name.trim() && state.newStudent.phone.trim() && state.newStudent.gender);
  const courseDone = () => Boolean(course() && batch());
  const canCreate = () => studentReady() && courseDone() && (!academicRequired() || academicComplete());

  const academicNames = () => {
    const pick = (list, value) => (list || []).find((item) => String(item.id) === String(value))?.name || "";
    return {
      university: pick(CATALOG.universities, state.academic.universityId),
      college: pick(CATALOG.colleges, state.academic.collegeId),
      specialization: pick(CATALOG.specializations, state.academic.specializationId),
      level: pick(CATALOG.levels, state.academic.levelId)
    };
  };

  const filteredStudents = () => {
    const q = state.studentQuery.trim();
    if (!q) return STUDENTS;
    return STUDENTS.filter((s) => s.name.includes(q) || s.phone.includes(q));
  };

  const filteredCourses = () => {
    const q = state.courseQuery.trim();
    if (!q) return COURSES;
    return COURSES.filter((c) => c.name.includes(q) || c.batches.some((b) => b.code.includes(q)));
  };

  /* ---------------- helpers ---------------- */
  const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (ch) => (
    { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[ch]
  ));
  const money = (value) => `${Number(value || 0).toLocaleString("en-US")} ر.ي`;
  const initial = (name) => (name || "؟").trim().charAt(0);

  const ICONS = {
    search: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg>',
    chevron: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="m6 9 6 6 6-6"/></svg>',
    check: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="m5 13 4 4L19 7"/></svg>',
    alert: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 9v4"/><path d="M12 17h.01"/><path d="M10.3 3.9 2.6 17a2 2 0 0 0 1.7 3h15.4a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0Z"/></svg>',
    wallet: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="3" y="6" width="18" height="13" rx="3"/><path d="M16 12h2"/></svg>',
    bank: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M3 10 12 4l9 6"/><path d="M5 10v9h14v-9"/><path d="M9 19v-5h6v5"/></svg>',
    phone: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="7" y="2" width="10" height="20" rx="3"/><path d="M11 18h2"/></svg>',
    card: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><rect x="2" y="5" width="20" height="14" rx="3"/><path d="M2 10h20"/></svg>',
    send: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M4 12h12"/><path d="m12 6 6 6-6 6"/></svg>'
  };

  /* ---------------- shared fragments ---------------- */
  function statusChip() {
    return canCreate()
      ? `<span class="status status--ok">${ICONS.check} جاهز للإنشاء</span>`
      : '<span class="status status--wait">بانتظار البيانات</span>';
  }

  function studentSearchHTML() {
    const rows = filteredStudents().map((s) => {
      const enrolled = s.enrolled.map((id) => COURSES.find((c) => c.id === id)?.name).filter(Boolean);
      return `
        <button type="button" class="result ${s.id === state.studentId ? "is-active" : ""}" data-act="pick-student" data-id="${s.id}">
          <span class="result__avatar">${esc(initial(s.name))}</span>
          <span class="result__main">
            <b>${esc(s.name)}</b>
            <small>${esc(s.phone)}</small>
            ${enrolled.length ? `<span class="tag tag--muted">مسجّل في: ${esc(enrolled.join("، "))}</span>` : ""}
          </span>
          ${s.id === state.studentId ? '<span class="result__meta">محدد</span>' : ""}
        </button>`;
    }).join("");

    return `
      <div class="searchbox">
        ${ICONS.search}
        <input id="studentQuery" data-field="studentQuery" type="search" autocomplete="off"
               placeholder="ابحث باسم الطالب أو رقم الهاتف..." value="${esc(state.studentQuery)}">
      </div>
      <div class="results" id="studentResults">${rows || '<p class="hint">لا نتائج مطابقة.</p>'}</div>`;
  }

  function newStudentHTML() {
    const s = state.newStudent;
    return `
      <div class="grid-2" style="margin:12px 20px 0">
        <label class="field"><span>الاسم بالعربية <b class="req">*</b></span>
          <input id="newName" data-field="newName" value="${esc(s.name)}" placeholder="مثال: أحمد محمد الشامي"></label>
        <label class="field"><span>رقم الهاتف <b class="req">*</b></span>
          <input id="newPhone" data-field="newPhone" value="${esc(s.phone)}" placeholder="7xxxxxxxx" inputmode="tel"></label>
        <label class="field"><span>الجنس <b class="req">*</b></span>
          <select id="newGender" data-field="newGender">
            <option value="">اختر الجنس</option>
            <option value="Male" ${s.gender === "Male" ? "selected" : ""}>ذكر</option>
            <option value="Female" ${s.gender === "Female" ? "selected" : ""}>أنثى</option>
          </select></label>
        <label class="field"><span>البريد الإلكتروني <em style="font-style:normal;color:var(--muted-2)">اختياري</em></span>
          <input id="newEmail" data-field="newEmail" value="${esc(s.email)}" placeholder="name@example.com"></label>
      </div>
      <p class="hint">الاسم الإنجليزي والبريد يمكن استكمالهما قبل إصدار الشهادة.</p>`;
  }

  function regTypeSwitchHTML() {
    return `
      <div class="switch" role="group" aria-label="نوع الطالب">
        <button type="button" data-act="reg-type" data-value="existing" class="${state.regType === "existing" ? "is-active" : ""}">طالب موجود</button>
        <button type="button" data-act="reg-type" data-value="new" class="${state.regType === "new" ? "is-active" : ""}">طالب جديد</button>
      </div>`;
  }

  const studentBlockHTML = () => regTypeSwitchHTML() + (state.regType === "existing" ? studentSearchHTML() : newStudentHTML());

  function coursePickerHTML() {
    const rows = filteredCourses().map((c) => {
      const enrolled = c.id === 2 && state.studentId === 11;
      return `
        <button type="button" class="course-row ${c.id === state.courseId ? "is-active" : ""}" data-act="pick-course" data-id="${c.id}" ${enrolled ? "disabled" : ""}>
          <span class="course-row__main">
            <b>${esc(c.name)}</b>
            <small>${esc(c.meta)} · ${c.batches.length} دفعة متاحة</small>
            ${c.requiresAcademic ? `<span class="tag">${ICONS.alert} تتطلب بيانات جامعية</span>` : ""}
            ${enrolled ? '<span class="tag tag--muted">مسجّل مسبقًا</span>' : ""}
          </span>
          <span class="course-row__price"><strong>${money(c.price)}</strong><em>رسوم الدورة</em></span>
        </button>`;
    }).join("");

    const batches = (course()?.batches || []).map((b) => `
      <button type="button" class="batch ${b.id === state.batchId ? "is-active" : ""}" data-act="pick-batch" data-id="${b.id}">
        ${esc(b.code)}<small>${b.seats} مقعد</small>
      </button>`).join("");

    return `
      <div class="searchbox">
        ${ICONS.search}
        <input id="courseQuery" data-field="courseQuery" type="search" autocomplete="off"
               placeholder="ابحث باسم الدورة أو كودها..." value="${esc(state.courseQuery)}">
      </div>
      <div class="results" id="courseResults">${rows || '<p class="hint">لا دورات مطابقة.</p>'}</div>
      <div class="batches">${batches}</div>`;
  }

  function academicBlockHTML() {
    if (!academicRequired()) return '<p class="hint">هذه الدورة لا تتطلب بيانات جامعية.</p>';

    const { universityId: u, collegeId: c, specializationId: sp, levelId: lv } = state.academic;
    const colleges = CATALOG.colleges.filter((x) => String(x.universityId) === String(u));
    const specs = CATALOG.specializations.filter((x) => String(x.collegeId) === String(c));
    const levels = CATALOG.levels.filter((x) => String(x.specializationId) === String(sp));
    const options = (list, selected, placeholder) => `<option value="">${placeholder}</option>` +
      list.map((x) => `<option value="${x.id}" ${String(x.id) === String(selected) ? "selected" : ""}>${esc(x.name)}</option>`).join("");

    return `
      <div class="academic">
        <label class="field"><span>الجامعة <b class="req">*</b></span>
          <select data-field="universityId">${options(CATALOG.universities, u, "اختر الجامعة")}</select></label>
        <label class="field"><span>الكلية <b class="req">*</b></span>
          <select data-field="collegeId" ${u ? "" : "disabled"}>${options(colleges, c, "اختر الكلية")}</select></label>
        <label class="field"><span>التخصص <b class="req">*</b></span>
          <select data-field="specializationId" ${c ? "" : "disabled"}>${options(specs, sp, "اختر التخصص")}</select></label>
        <label class="field"><span>المستوى الدراسي <b class="req">*</b></span>
          <select data-field="levelId" ${sp ? "" : "disabled"}>${options(levels, lv, "اختر المستوى")}</select></label>
      </div>`;
  }

  function actionBarHTML() {
    const disabled = canCreate() ? "" : "disabled";
    return `
      <div class="action-bar">
        <button type="button" class="btn btn--primary btn--grow" data-act="create" ${disabled}>
          ${ICONS.check} إنشاء ودفع الآن <span class="kbd">F2</span>
        </button>
        <button type="button" class="btn btn--ghost" data-act="create" ${disabled}>
          ${ICONS.send} إنشاء وإرسال للكاشير
        </button>
      </div>`;
  }

  /* ---------------- design B: accordion ---------------- */
  function accSection(key, step, title, summary, body, done, chip) {
    const open = state.openSection === key;
    return `
      <section class="acc ${open ? "is-open" : ""} ${done ? "is-done" : ""}">
        <button type="button" class="acc__head" data-act="toggle" data-key="${key}">
          <span class="acc__step">${done ? ICONS.check : step}</span>
          <span class="acc__titles"><b>${title}</b><small>${summary}</small></span>
          <span class="acc__chip">${chip}</span>
          <span class="acc__chev">${ICONS.chevron}</span>
        </button>
        <div class="acc__body">${body}</div>
      </section>`;
  }

  function designB() {
    const s = student();
    const studentSummary = studentReady()
      ? (state.regType === "existing" ? `${esc(s?.name || "")} · ${esc(s?.phone || "")}` : `${esc(state.newStudent.name)} · ${esc(state.newStudent.phone)}`)
      : "لم يتم اختيار طالب بعد";

    const c = course();
    const b = batch();
    const courseSummary = courseDone() ? `${esc(c.name)} · ${esc(b.code)}` : "اختر الدورة والدفعة";
    const names = academicNames();
    const academicSummary = !academicRequired()
      ? "هذه الدورة لا تتطلب بيانات جامعية"
      : academicComplete()
        ? `${esc(names.university)} · ${esc(names.level)}`
        : "أكمل الجامعة والكلية والتخصص والمستوى";

    return `
      <div class="panel__head">
        <div><p class="eyebrow">تصميم ب · أقسام قابلة للطي</p><h2>بيانات التسجيل</h2></div>
        ${statusChip()}
      </div>
      <div class="accordion">
        ${accSection("student", 1, "الطالب", studentSummary, studentBlockHTML(), studentReady(),
          studentReady() ? '<span class="tag tag--ok">تم</span>' : '<span class="tag">مطلوب</span>')}
        ${accSection("course", 2, "الدورة والدفعة", courseSummary, coursePickerHTML(), courseDone(),
          courseDone() ? '<span class="tag tag--ok">تم</span>' : '<span class="tag">مطلوب</span>')}
        ${accSection("academic", 3, "البيانات الجامعية", academicSummary, academicBlockHTML(), academicRequired() && academicComplete(),
          !academicRequired()
            ? '<span class="tag tag--muted">لا يتطلب</span>'
            : academicComplete() ? '<span class="tag tag--ok">تم</span>' : '<span class="tag">مطلوب</span>')}
      </div>
      ${actionBarHTML()}`;
  }

  /* ---------------- design C: two columns ---------------- */
  function designC() {
    return `
      <div class="panel__head">
        <div><p class="eyebrow">تصميم ج · عمودان</p><h2>بيانات التسجيل</h2></div>
        ${statusChip()}
      </div>
      <div class="cols">
        <div class="col">
          <p class="section-label"><span>الطالب</span><span class="muted">${studentReady() ? "جاهز" : "مطلوب"}</span></p>
          ${studentBlockHTML()}
        </div>
        <div class="col">
          <p class="section-label"><span>الدورة والدفعة</span><span class="muted">${filteredCourses().length} دورة متاحة</span></p>
          ${coursePickerHTML()}
          <p class="section-label"><span>البيانات الجامعية</span>
            <span class="muted">${academicRequired() ? (academicComplete() ? "مكتملة" : "مطلوبة لهذه الدورة") : "لا تتطلبها هذه الدورة"}</span></p>
          ${academicBlockHTML()}
        </div>
      </div>
      ${actionBarHTML()}`;
  }

  /* ---------------- summary rail ---------------- */
  function summaryHTML() {
    const s = student();
    const c = course();
    const b = batch();
    const name = state.regType === "existing" ? (s?.name || "") : state.newStudent.name;
    const phone = state.regType === "existing" ? (s?.phone || "") : state.newStudent.phone;
    const names = academicNames();
    const academicLine = !academicRequired()
      ? '<span class="tag tag--muted">لا تتطلبها الدورة</span>'
      : academicComplete()
        ? `<span class="tag tag--ok">${esc(names.university)} · ${esc(names.level)}</span>`
        : '<span class="tag">ناقصة</span>';

    return `
      <div class="panel__head">
        <div><p class="eyebrow">وضع POS</p><h2>ملخص التسجيل</h2></div>
        <span class="status ${canCreate() ? "status--ok" : "status--wait"}">${canCreate() ? "جاهز" : "بانتظار"}</span>
      </div>
      <div class="summary-body">
        <div class="student-card ${name ? "" : "is-empty"}">
          <span class="student-card__avatar">${esc(initial(name))}</span>
          <span>
            <b>${name ? esc(name) : "لم يتم اختيار طالب"}</b>
            <small>${phone ? esc(phone) : "ابحث عن طالب أو أنشئ طالبًا جديدًا"}</small>
          </span>
        </div>

        <div class="price-list">
          <div class="price-row"><span>الدورة</span><strong>${c ? esc(c.name) : "—"}</strong></div>
          <div class="price-row"><span>الدفعة</span><strong>${b ? esc(b.code) : "—"}</strong></div>
          <div class="price-row"><span>رسوم الدورة</span><strong>${money(c?.price || 0)}</strong></div>
          <div class="price-row"><span>الخصم / الإعفاء</span><strong>0 ر.ي</strong></div>
          <div class="price-row price-row--total"><span>الإجمالي المطلوب</span><strong>${money(b ? c.price : 0)}</strong></div>
        </div>

        <div class="acad-line"><b>البيانات الجامعية</b>${academicLine}</div>

        <div>
          <p class="section-label" style="padding:0 0 8px"><span>طريقة الدفع</span></p>
          <div class="methods">
            ${METHODS.map((m) => `
              <button type="button" class="method ${state.method === m.id ? "is-active" : ""}" data-act="method" data-id="${m.id}">
                ${ICONS[m.icon]}${m.label}
              </button>`).join("")}
          </div>
        </div>

        <div class="cta">
          <button type="button" class="btn btn--primary" data-act="create" ${canCreate() ? "" : "disabled"}>
            ${ICONS.check} إنشاء ودفع الآن
          </button>
          <button type="button" class="btn btn--ghost" data-act="create" ${canCreate() ? "" : "disabled"}>
            ${ICONS.send} إنشاء وإرسال للكاشير
          </button>
        </div>
        <p class="foot-note">بيانات تجريبية فقط — هذه الصفحة لا تحفظ شيئًا في قاعدة البيانات.</p>
      </div>`;
  }

  /* ---------------- render ---------------- */
  const mainPanel = document.getElementById("mainPanel");
  const summaryPanel = document.getElementById("summaryPanel");
  const stage = document.getElementById("stage");
  const labNote = document.getElementById("labNote");

  const NOTES = {
    b: "التصميم ب — أقسام قابلة للطي مع فتح تلقائي للخطوة التالية",
    c: "التصميم ج — عمودان: الطالب في عمود، والدورة والبيانات الجامعية في عمود"
  };

  function render() {
    document.querySelectorAll("[data-design]").forEach((btn) => btn.classList.toggle("is-active", btn.dataset.design === state.design));
    document.querySelectorAll("[data-viewport]").forEach((btn) => btn.classList.toggle("is-active", btn.dataset.viewport === state.viewport));
    stage.dataset.viewport = state.viewport;
    labNote.textContent = NOTES[state.design];
    mainPanel.innerHTML = state.design === "b" ? designB() : designC();
    summaryPanel.innerHTML = summaryHTML();
    restoreFocus();
  }

  function restoreFocus() {
    if (!state.focusId) return;
    const el = document.getElementById(state.focusId);
    if (!el) return;
    el.focus();
    if (typeof el.setSelectionRange === "function" && typeof el.value === "string") {
      const end = el.value.length;
      try { el.setSelectionRange(end, end); } catch { /* selects and email inputs */ }
    }
  }

  /* ---------------- interaction ---------------- */
  function openNextStep() {
    if (!studentReady()) { state.openSection = "student"; return; }
    if (!courseDone()) { state.openSection = "course"; return; }
    if (academicRequired() && !academicComplete()) { state.openSection = "academic"; return; }
    state.openSection = null;
  }

  function toast(message, kind) {
    const host = document.getElementById("toastHost");
    const node = document.createElement("div");
    node.className = `toast toast--${kind || "ok"}`;
    node.innerHTML = `${kind === "warn" ? ICONS.alert : ICONS.check}<span>${esc(message)}</span>`;
    host.appendChild(node);
    setTimeout(() => node.remove(), 3200);
  }

  document.addEventListener("click", (event) => {
    const designBtn = event.target.closest("button[data-design]");
    if (designBtn) { state.design = designBtn.dataset.design; render(); return; }

    const viewBtn = event.target.closest("button[data-viewport]");
    if (viewBtn) { state.viewport = viewBtn.dataset.viewport; render(); return; }

    const action = event.target.closest("[data-act]");
    if (!action) return;

    switch (action.dataset.act) {
      case "reg-type":
        state.regType = action.dataset.value;
        render();
        return;
      case "pick-student":
        state.studentId = Number(action.dataset.id);
        openNextStep();
        render();
        return;
      case "pick-course":
        state.courseId = Number(action.dataset.id);
        state.batchId = course()?.batches[0]?.id ?? null;
        state.academic = { universityId: "", collegeId: "", specializationId: "", levelId: "" };
        openNextStep();
        render();
        return;
      case "pick-batch":
        state.batchId = Number(action.dataset.id);
        openNextStep();
        render();
        return;
      case "toggle":
        state.openSection = state.openSection === action.dataset.key ? null : action.dataset.key;
        render();
        return;
      case "method":
        state.method = action.dataset.id;
        render();
        return;
      case "create":
        if (!canCreate()) { toast("أكمل بيانات الطالب والدورة أولًا.", "warn"); return; }
        toast(`تم إنشاء تسجيل تجريبي: ${state.regType === "existing" ? student()?.name : state.newStudent.name} — ${course().name} (${batch().code})`);
        return;
    }
  });

  document.addEventListener("input", (event) => {
    const field = event.target.closest("[data-field]");
    if (!field) return;

    switch (field.dataset.field) {
      case "studentQuery": state.studentQuery = field.value; state.focusId = "studentQuery"; break;
      case "courseQuery": state.courseQuery = field.value; state.focusId = "courseQuery"; break;
      case "newName": state.newStudent.name = field.value; state.focusId = "newName"; break;
      case "newPhone": state.newStudent.phone = field.value; state.focusId = "newPhone"; break;
      case "newEmail": state.newStudent.email = field.value; state.focusId = "newEmail"; break;
      default: return;
    }
    render();
  });

  document.addEventListener("change", (event) => {
    const field = event.target.closest("[data-field]");
    if (!field) return;

    switch (field.dataset.field) {
      case "newGender":
        state.newStudent.gender = field.value;
        break;
      case "universityId":
        state.academic = { universityId: field.value, collegeId: "", specializationId: "", levelId: "" };
        break;
      case "collegeId":
        state.academic = { ...state.academic, collegeId: field.value, specializationId: "", levelId: "" };
        break;
      case "specializationId":
        state.academic = { ...state.academic, specializationId: field.value, levelId: "" };
        break;
      case "levelId":
        state.academic = { ...state.academic, levelId: field.value };
        break;
      default:
        return;
    }
    state.focusId = null;
    openNextStep();
    render();
  });

  const params = new URLSearchParams(location.search);
  const num = (key) => (params.has(key) ? Number(params.get(key)) : null);
  if (params.get("design") === "c") state.design = "c";
  if (params.get("viewport") === "phone") state.viewport = "phone";
  if (params.get("type") === "new") state.regType = "new";
  if (num("student")) state.studentId = num("student");
  if (num("course")) {
    state.courseId = num("course");
    state.batchId = course()?.batches[0]?.id ?? null;
  }
  if (num("batch")) state.batchId = num("batch");
  ["universityId", "collegeId", "specializationId", "levelId"].forEach((key) => {
    const value = params.get(key);
    if (value) state.academic[key] = Number(value);
  });
  if (params.get("open")) state.openSection = params.get("open");

  window.addEventListener("error", (event) => {
    document.title = "ERR: " + event.message;
    labNote.textContent = "خطأ في الصفحة: " + event.message;
  });

  render();
})();
