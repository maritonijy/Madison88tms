(() => {
    const form = document.querySelector(".admin-filter-panel");
    if (!form) return;

    let searchTimer;
    const submit = () => form.submit();

    form.querySelectorAll('select, input[type="date"]').forEach(field => field.addEventListener("change", submit));

    form.querySelector('input[name="search"]')?.addEventListener("input", () => {
        clearTimeout(searchTimer);
        searchTimer = setTimeout(submit, 450);
    });
})();
