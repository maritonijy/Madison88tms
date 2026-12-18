(() => {
    const storagePrefix = "madison88:draft:";

    function storageKey(form) {
        const account = encodeURIComponent(form.dataset.accountEmail || "signed-in");
        const route = encodeURIComponent(form.dataset.draftUrl || window.location.pathname);
        return `${storagePrefix}${account}:${route}`;
    }

    window.MadisonDraftRecovery = {
        save(form, payload) {
            if (!form?.dataset.draftUrl) return;
            try {
                window.localStorage.setItem(storageKey(form), JSON.stringify({
                    version: 1,
                    savedAt: Date.now(),
                    payload
                }));
            } catch (error) {
                console.warn("The browser could not keep a local draft backup.", error);
            }
        },

        load(form) {
            if (!form?.dataset.draftUrl) return null;
            try {
                const raw = window.localStorage.getItem(storageKey(form));
                if (!raw) return null;
                const saved = JSON.parse(raw);
                return saved?.version === 1 ? saved.payload : null;
            } catch (error) {
                console.warn("The local draft backup could not be read.", error);
                return null;
            }
        },

        clear(form) {
            try {
                window.localStorage.removeItem(storageKey(form));
            } catch (error) {
                console.warn("The local draft backup could not be cleared.", error);
            }
        }
    };
})();
