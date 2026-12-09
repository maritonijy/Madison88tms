(() => {
    "use strict";

    const filterForm = document.querySelector("[data-audit-filters]");
    const dialog = document.getElementById("auditDetailsDialog");

    if (filterForm) {
        const search = filterForm.querySelector('input[name="q"]');
        let searchTimer;

        const submitFilters = () => {
            if (typeof filterForm.requestSubmit === "function") filterForm.requestSubmit();
            else filterForm.submit();
        };

        search?.addEventListener("input", () => {
            clearTimeout(searchTimer);
            searchTimer = setTimeout(submitFilters, 350);
        });

        for (const field of filterForm.querySelectorAll("select, input[type=\"date\"]")) {
            field.addEventListener("change", submitFilters);
        }
    }

    if (!dialog) return;

    function closeDialog() {
        if (typeof dialog.close === "function") dialog.close();
        else dialog.removeAttribute("open");
    }

    function text(value) {
        return value && value.trim().length > 0 ? value.trim() : "—";
    }

    for (const button of document.querySelectorAll("[data-audit-details]")) {
        button.addEventListener("click", () => {
            const data = button.dataset;
            for (const field of dialog.querySelectorAll("[data-audit-field]")) {
                const name = field.dataset.auditField;
                const key = name === "user-agent" ? "userAgent" : name;
                field.textContent = text(data[key]);
            }
            if (typeof dialog.showModal === "function") dialog.showModal();
            else dialog.setAttribute("open", "");
        });
    }

    for (const button of document.querySelectorAll("[data-modal-close]")) {
        button.addEventListener("click", closeDialog);
    }

    dialog.addEventListener("click", event => {
        if (event.target === dialog) closeDialog();
    });

    // Clear filters resets every field and keeps a clean URL.
    for (const clear of document.querySelectorAll("[data-audit-clear]")) {
        clear.addEventListener("click", event => {
            const form = clear.closest("form");
            if (!form) return;
            event.preventDefault();
            form.reset();
            for (const select of form.querySelectorAll("select")) select.selectedIndex = 0;
            window.location.href = clear.getAttribute("href") || window.location.pathname;
        });
    }
})();
