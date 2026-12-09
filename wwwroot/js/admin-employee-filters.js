(() => {
    const form = document.querySelector("[data-admin-filter-form]");
    if (!form) return;

    const search = form.querySelector('input[name="q"]');
    const focusKey = "madison88-admin-employees-focus";
    let searchTimer;

    const submit = () => {
        try {
            sessionStorage.setItem(focusKey, "1");
        } catch (error) {
            console.error("Unable to remember the search focus.", error);
        }
        if (typeof form.requestSubmit === "function") form.requestSubmit();
        else form.submit();
    };

    search?.addEventListener("input", () => {
        clearTimeout(searchTimer);
        searchTimer = setTimeout(submit, 400);
    });

    form.querySelector("select")?.addEventListener("change", () => {
        clearTimeout(searchTimer);
        submit();
    });

    // Continue typing where the caret was after the automatic search reloads the page.
    let refocus = false;
    try {
        refocus = sessionStorage.getItem(focusKey) === "1";
        sessionStorage.removeItem(focusKey);
    } catch (error) {
        console.error("Unable to restore the search focus.", error);
    }

    if (refocus && search) {
        search.focus({ preventScroll: true });
        const end = search.value.length;
        if (typeof search.setSelectionRange === "function") search.setSelectionRange(end, end);
    }
})();
