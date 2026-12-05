// Runs before paint so the shell can switch to its compact app layout without a flash.
(function () {
    try {
        var standalone = false;
        try {
            standalone = !!(window.matchMedia && window.matchMedia('(display-mode: standalone)').matches);
        } catch (e) {
            standalone = false;
        }
        if (!standalone) {
            try {
                standalone = !!(window.navigator && window.navigator.standalone === true);
            } catch (e) {
                standalone = false;
            }
        }
        if (standalone) {
            document.documentElement.classList.add('is-standalone');
        }
    } catch (e) {
    }
})();
