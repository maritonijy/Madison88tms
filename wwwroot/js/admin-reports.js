(() => {
    "use strict";

    const form = document.querySelector("[data-report-filters]");
    if (!form) return;

    const search = form.querySelector("[data-report-search]");
    let timer;

    const submitFilters = () => {
        if (typeof form.requestSubmit === "function") form.requestSubmit();
        else form.submit();
    };

    for (const select of form.querySelectorAll("select")) {
        select.addEventListener("change", submitFilters);
    }

    for (const input of form.querySelectorAll("input[type='month']")) {
        input.addEventListener("change", submitFilters);
    }

    search?.addEventListener("input", () => {
        clearTimeout(timer);
        timer = setTimeout(submitFilters, 350);
    });
})();
