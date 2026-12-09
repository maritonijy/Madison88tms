(() => {
    const list = document.getElementById("employeePdfForms");
    const search = document.getElementById("pdfSearch");
    const column = document.getElementById("pdfSortColumn");
    const direction = document.getElementById("pdfSortDirection");
    if (!list || !search || !column || !direction) return;

    const cards = [...list.querySelectorAll(".employee-pdf-record")];
    const filterAndSort = () => {
        const query = search.value.trim().toLocaleLowerCase();
        const key = column.value;
        cards.sort((left, right) => {
            const leftValue = left.dataset[key] || "";
            const rightValue = right.dataset[key] || "";
            const difference = key === "date"
                ? new Date(leftValue).getTime() - new Date(rightValue).getTime()
                : leftValue.localeCompare(rightValue, undefined, { sensitivity: "base", numeric: true });
            return direction.value === "asc" ? difference : -difference;
        });
        for (const card of cards) {
            card.hidden = !card.textContent.toLocaleLowerCase().includes(query);
            list.append(card);
        }
    };
    search.addEventListener("input", filterAndSort);
    column.addEventListener("change", filterAndSort);
    direction.addEventListener("change", filterAndSort);
    filterAndSort();
})();
