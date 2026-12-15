(() => {
    "use strict";

    const dataElement = document.getElementById("departmentPositions");
    let positions = {};
    try {
        positions = dataElement ? JSON.parse(dataElement.textContent || "{}") : {};
    } catch (error) {
        console.error("The department and position list could not be read.", error);
    }

    function normalize(value) {
        return (value || "").trim().toLowerCase();
    }

    function findPositions(department) {
        const key = Object.keys(positions).find(name => normalize(name) === normalize(department));
        return key ? positions[key] : [];
    }

    function fillPositions(departmentSelect, positionSelect, selected) {
        if (!departmentSelect || !positionSelect) return;
        const list = findPositions(departmentSelect.value);
        positionSelect.innerHTML = "";

        const placeholder = document.createElement("option");
        placeholder.value = "";
        placeholder.textContent = list.length === 0 ? "Choose a department first" : "Choose a position";
        positionSelect.appendChild(placeholder);

        for (const position of list) {
            const option = document.createElement("option");
            option.value = position;
            option.textContent = position;
            if (selected && normalize(position) === normalize(selected)) option.selected = true;
            positionSelect.appendChild(option);
        }
    }

    for (const select of document.querySelectorAll("[data-department-select]")) {
        const target = document.getElementById(select.dataset.target || "");
        if (!target) continue;
        select.addEventListener("change", () => fillPositions(select, target));
        fillPositions(select, target);
    }

    // Dialogs
    const addDialog = document.getElementById("managedUserDialog");
    const editDialog = document.getElementById("editUserDialog");

    function openDialog(dialog) {
        if (!dialog) return;
        if (typeof dialog.showModal === "function") dialog.showModal();
        else dialog.setAttribute("open", "");
    }

    function closeDialog(dialog) {
        if (!dialog) return;
        if (typeof dialog.close === "function") dialog.close();
        else dialog.removeAttribute("open");
    }

    for (const button of document.querySelectorAll("[data-user-add]")) {
        button.addEventListener("click", () => {
            const addForm = addDialog?.querySelector("form");
            addForm?.reset();
            const department = addDialog?.querySelector("[data-department-select]");
            const position = addDialog?.querySelector("[data-position-select]");
            fillPositions(department, position);
            openDialog(addDialog);
        });
    }

    for (const button of document.querySelectorAll("[data-modal-close]")) {
        button.addEventListener("click", () => {
            closeDialog(button.closest("dialog"));
        });
    }

    for (const dialog of document.querySelectorAll("dialog.admin-modal")) {
        dialog.addEventListener("click", event => {
            if (event.target === dialog) closeDialog(dialog);
        });
    }

    // Edit dialog values
    const editForm = editDialog?.querySelector("form");
    let statusConfirmationPending = false;

    function setField(name, value) {
        const field = editForm?.querySelector(`[data-edit-field="${name}"]`);
        if (!field) return;
        field.value = value || "";
    }

    for (const button of document.querySelectorAll("[data-user-edit]")) {
        button.addEventListener("click", () => {
            if (editForm) editForm.dataset.originalStatus = button.dataset.status || "";
            setField("id", button.dataset.userId);
            setField("firstName", button.dataset.firstName);
            setField("lastName", button.dataset.lastName);
            setField("email", button.dataset.email);
            setField("accountType", button.dataset.accountType);
            setField("status", button.dataset.status);

            const emailNote = editDialog?.querySelector("[data-edit-user-email]");
            if (emailNote) emailNote.textContent = button.dataset.email || "";

            const department = editDialog?.querySelector("[data-department-select]");
            if (department) department.value = button.dataset.department || "";
            const position = editDialog?.querySelector("[data-position-select]");
            fillPositions(department, position, button.dataset.position);

            openDialog(editDialog);
        });
    }

    editForm?.addEventListener("submit", event => {
        const status = normalize(editForm.querySelector('[data-edit-field="status"]')?.value);
        const originalStatus = normalize(editForm.dataset.originalStatus);
        if (originalStatus === "inactive" || status !== "inactive" || editForm.dataset.confirmBypass === "true") {
            delete editForm.dataset.confirmBypass;
            return;
        }

        event.preventDefault();
        if (statusConfirmationPending) return;
        statusConfirmationPending = true;
        window.confirmAction({
            title: "Deactivate account",
            message: "Are you sure you want to deactivate this account? The user will be signed out and unable to sign in."
        }).then(confirmed => {
            if (!confirmed) return;
            editForm.dataset.confirmBypass = "true";
            editForm.requestSubmit();
        }).catch(error => {
            console.error("Account deactivation could not be confirmed.", error);
        }).finally(() => {
            statusConfirmationPending = false;
        });
    });

    // Submit the server-backed filter as the user searches or changes a dropdown.
    // The debounce prevents a request on every keystroke while keeping results current.
    const filterForm = document.querySelector("[data-user-filters]");
    if (filterForm) {
        const search = filterForm.querySelector("[data-user-search]");
        let timer;
        const submitFilters = () => {
            if (typeof filterForm.requestSubmit === "function") filterForm.requestSubmit();
            else filterForm.submit();
        };

        for (const select of filterForm.querySelectorAll("select")) {
            select.addEventListener("change", submitFilters);
        }

        search?.addEventListener("input", () => {
            clearTimeout(timer);
            timer = setTimeout(submitFilters, 350);
        });
    }
})();
