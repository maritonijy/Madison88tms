(() => {
    const storageKey = "madison88-scroll-state";
    const maximumAgeMs = 30_000;

    const savePosition = ({ destinationPath = null, restoreAnyPath = false } = {}) => {
        try {
            window.sessionStorage.setItem(storageKey, JSON.stringify({
                x: window.scrollX,
                y: window.scrollY,
                destinationPath,
                restoreAnyPath,
                savedAt: Date.now()
            }));
        } catch {
            // Scroll preservation is best-effort when session storage is unavailable.
        }
    };

    const clearPosition = () => {
        try {
            window.sessionStorage.removeItem(storageKey);
        } catch {
            // Ignore storage errors; preservation is best-effort.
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

        if (!savedPosition) return;

        let state;
        try {
            state = JSON.parse(savedPosition);
        } catch {
            state = { x: 0, y: Number(savedPosition) };
        }

        const position = {
            x: Number(state?.x ?? 0),
            y: Number(state?.y ?? 0)
        };
        const savedAt = Number(state?.savedAt ?? 0);
        const destinationPath = state?.destinationPath;
        const isFresh = !savedAt || Date.now() - savedAt <= maximumAgeMs;
        const isExpectedPage = Boolean(state?.restoreAnyPath)
            || !destinationPath
            || destinationPath === window.location.pathname;

        if (!isFresh || !isExpectedPage
            || !Number.isFinite(position.x) || !Number.isFinite(position.y)
            || position.x < 0 || position.y < 0) {
            return;
        }

        const restore = () => window.requestAnimationFrame(() => {
            window.requestAnimationFrame(() => window.scrollTo({
                left: position.x,
                top: position.y,
                behavior: "auto"
            }));
        });

        // Wait for the refreshed page, fonts, and layout to be painted first.
        if (document.fonts?.ready) document.fonts.ready.then(restore, restore);
        else restore();
    };

    document.addEventListener("submit", event => {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || form.id === "logoutForm") return;

        const submitterTarget = event.submitter?.getAttribute("formtarget");
        const formTarget = submitterTarget || form.getAttribute("target") || "_self";
        if (formTarget && formTarget !== "_self") return;

        // Form saves can redirect through a different POST endpoint before
        // returning to the same page, so restore on the next page regardless
        // of the redirect path.
        savePosition({ restoreAnyPath: true });
        queueMicrotask(() => {
            if (event.defaultPrevented) clearPosition();
        });
    }, true);

    document.addEventListener("click", event => {
        const target = event.target;
        const link = target instanceof Element ? target.closest("a[href]") : null;
        if (!link || link.target === "_blank" || link.origin !== window.location.origin) {
            return;
        }

        if (event.defaultPrevented || event.button > 0
            || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
            return;
        }

        // Daily period navigation is handled in place by admin-dashboard.js;
        // do not leave a stale scroll position for a later full-page visit.
        if (link.matches(".admin-daily-dashboard .admin-chart-nav-button")) return;

        const destination = new URL(link.href);
        const samePageWithNewState = destination.pathname === window.location.pathname
            && destination.search !== window.location.search;
        if (samePageWithNewState) {
            savePosition({ destinationPath: destination.pathname });
        }
    }, true);

    window.addEventListener("pageshow", restorePosition, { once: true });
})();
