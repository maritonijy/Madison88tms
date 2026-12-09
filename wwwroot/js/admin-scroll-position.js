(() => {
    const storageKey = `madison88-admin-scroll:${window.location.pathname}`;

    const savePosition = () => {
        try {
            window.sessionStorage.setItem(storageKey, String(window.scrollY));
        } catch {
            // Scroll preservation is best-effort when session storage is unavailable.
        }
    };

    const restorePosition = () => {
        let savedPosition = null;

        try {
            savedPosition = window.sessionStorage.getItem(storageKey);
            window.sessionStorage.removeItem(storageKey);
        } catch {
            return;
        }

        const position = Number(savedPosition);
        if (!Number.isFinite(position) || position < 0) {
            return;
        }

        // Wait for the refreshed table and its layout to be painted before restoring.
        window.requestAnimationFrame(() => {
            window.requestAnimationFrame(() => window.scrollTo(0, position));
        });
    };

    document.addEventListener("submit", (event) => {
        const form = event.target;
        if (form instanceof HTMLFormElement && form.matches(
            "[data-report-filters], [data-audit-filters], [data-user-filters], [data-admin-filter-form]"
        )) {
            savePosition();
        }
    }, true);

    document.addEventListener("click", (event) => {
        const target = event.target;
        const link = target instanceof Element ? target.closest("a[href]") : null;
        if (!link || link.target === "_blank" || link.origin !== window.location.origin) {
            return;
        }

        const destination = new URL(link.href);
        const pagination = link.closest(".admin-pagination") !== null;
        if (destination.searchParams.has("page") || pagination) {
            savePosition();
        }
    }, true);

    window.addEventListener("pageshow", restorePosition, { once: true });
})();
