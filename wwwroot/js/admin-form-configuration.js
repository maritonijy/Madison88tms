(() => {
    "use strict";

    const form = document.querySelector("[data-form-configuration]");
    if (!form) return;

    const fields = [...form.querySelectorAll("textarea, input:not([type='hidden']), select")];
    const editButton = form.querySelector("[data-form-config-edit]");
    const cancelButton = form.querySelector("[data-form-config-cancel]");
    const saveButton = form.querySelector("[data-form-config-save]");
    const resultDialog = document.querySelector("[data-form-config-result]");
    const resultData = document.querySelector("[data-form-config-result-data]");
    const originalValues = fields.map(field => field.value);

    function setEditing(value) {
        fields.forEach(field => field.disabled = !value);
        if (editButton) editButton.hidden = value;
        if (cancelButton) cancelButton.hidden = !value;
        if (saveButton) saveButton.hidden = !value;
        form.classList.toggle("is-editing", value);
    }

    function showResult(titleText, messageText, isError = false) {
        if (!resultDialog) return;
        const title = document.getElementById("form-configuration-result-title");
        const message = document.getElementById("form-configuration-result-message");
        if (title) title.textContent = titleText;
        if (message) message.textContent = messageText;
        resultDialog.classList.toggle("is-error", isError);
        if (typeof resultDialog.showModal === "function") resultDialog.showModal();
        else resultDialog.setAttribute("open", "");
    }

    editButton?.addEventListener("click", () => setEditing(true));

    cancelButton?.addEventListener("click", () => {
        fields.forEach((field, index) => field.value = originalValues[index]);
        setEditing(false);
    });

    form.addEventListener("submit", event => {
        const changed = fields.some((field, index) => field.value !== originalValues[index]);
        if (!changed) {
            event.preventDefault();
            setEditing(false);
            showResult(
                "No changes made",
                "No configuration changes were made. The existing configuration was kept."
            );
            return;
        }

        if (saveButton) saveButton.disabled = true;
    });

    document.querySelectorAll("[data-form-config-close]").forEach(button => {
        button.addEventListener("click", () => resultDialog?.close());
    });

    const notice = resultData?.dataset.notice?.trim();
    const error = resultData?.dataset.error?.trim();
    const noChanges = resultData?.dataset.noChanges === "True" || resultData?.dataset.noChanges === "true";
    if (notice || error) {
        showResult(
            error ? "Configuration not saved" : (noChanges ? "No changes made" : "Configuration saved"),
            notice || error,
            Boolean(error)
        );
    }

    setEditing(false);
})();
