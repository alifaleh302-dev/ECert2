// University → college → specialization → level: keep each list to the chosen parent.
// Enhancement only — with this file blocked every option stays visible and the server still
// validates the chain it receives.
(function () {
    'use strict';

    const roots = document.querySelectorAll('[data-academic-cascade]');
    roots.forEach(init);

    function init(root) {
        const university = root.querySelector('[data-cascade-university]');
        const college = root.querySelector('[data-cascade-college]');
        const specialization = root.querySelector('[data-cascade-specialization]');
        const level = root.querySelector('[data-cascade-level]');

        const filter = (select, attribute, parent) => {
            const value = parent.value;
            [...select.options].forEach(option => {
                if (!option.value) return;
                const parentId = option.dataset[attribute];
                option.hidden = Boolean(value) && parentId && parentId !== value;
            });
        };

        const reset = (...selects) => selects.forEach(select => { if (select) select.value = ''; });

        university?.addEventListener('change', () => {
            reset(college, specialization, level);
            filter(college, 'universityId', university);
        });
        college?.addEventListener('change', () => {
            reset(specialization, level);
            filter(specialization, 'collegeId', college);
        });
        specialization?.addEventListener('change', () => {
            reset(level);
            filter(level, 'specializationId', specialization);
        });

        if (university?.value) filter(college, 'universityId', university);
        if (college?.value) filter(specialization, 'collegeId', college);
        if (specialization?.value) filter(level, 'specializationId', specialization);
    }
})();
