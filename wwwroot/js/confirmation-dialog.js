(() => {
    let activeConfirmation = null;
    let activeResolver = null;
    let dialog = null;
    let cancelButton = null;

    function getDialog() {
        if (dialog) return dialog;

        dialog = document.createElement("dialog");
        dialog.id = "confirmationDialog";
        dialog.className = "confirmation-dialog";
        dialog.setAttribute("aria-labelledby", "confirmationDialogTitle");
        dialog.setAttribute("aria-describedby", "confirmationDialogMessage");

        const content = document.createElement("div");
        content.className = "confirmation-dialog-content";

        const title = document.createElement("h2");
        title.id = "confirmationDialogTitle";
        title.className = "confirmation-dialog-title";

        const message = document.createElement("p");
        message.id = "confirmationDialogMessage";
        message.className = "confirmation-dialog-message";

        const actions = document.createElement("div");
        actions.className = "confirmation-dialog-actions";

        const cancel = document.createElement("button");
        cancel.type = "button";
        cancel.className = "button button-secondary confirmation-dialog-cancel";
        cancel.textContent = "No";

        const confirm = document.createElement("button");
        confirm.type = "button";
        confirm.className = "button button-primary confirmation-dialog-confirm";
        confirm.textContent = "Yes";

        actions.append(cancel, confirm);
        content.append(title, message, actions);
        dialog.append(content);
        document.body.append(dialog);

        const finish = confirmed => {
            if (!dialog.open || !activeResolver) return;
            dialog.close();
            const resolve = activeResolver;
            activeResolver = null;
            activeConfirmation = null;
            resolve(confirmed);
        };
        cancel.addEventListener("click", () => finish(false));
        confirm.addEventListener("click", () => finish(true));
        dialog.addEventListener("cancel", event => {
            event.preventDefault();
            finish(false);
        });
        dialog.addEventListener("click", event => {
            if (event.target === dialog) finish(false);
        });

        cancelButton = cancel;
        return dialog;
    }

    window.confirmAction = ({ title = "Confirm action", message, confirmFirst = true } = {}) => {
        if (!message) return Promise.reject(new Error("A confirmation message is required."));
        if (activeConfirmation) return Promise.resolve(false);

        const dialog = getDialog();
        if (typeof dialog.showModal !== "function") {
            return Promise.reject(new Error("Confirmation dialogs are not supported in this browser."));
        }

        dialog.querySelector("#confirmationDialogTitle").textContent = title;
        dialog.querySelector("#confirmationDialogMessage").textContent = message;
        const actions = dialog.querySelector(".confirmation-dialog-actions");
        actions.classList.toggle("confirm-first", confirmFirst);
        const cancel = actions.querySelector(".confirmation-dialog-cancel");
        const confirm = actions.querySelector(".confirmation-dialog-confirm");
        actions.replaceChildren(...(confirmFirst ? [confirm, cancel] : [cancel, confirm]));

        activeConfirmation = new Promise(resolve => {
            activeResolver = resolve;
            try {
                dialog.showModal();
            } catch (error) {
                activeResolver = null;
                activeConfirmation = null;
                throw error;
            }
            cancelButton.focus({ preventScroll: true });
        });

        return activeConfirmation;
    };

    document.addEventListener("submit", event => {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || !form.dataset.confirmMessage) return;

        if (form.dataset.confirmBypass === "true") {
            delete form.dataset.confirmBypass;
            return;
        }

        event.preventDefault();
        event.stopImmediatePropagation();
        if (form.dataset.confirmPending === "true") return;
        form.dataset.confirmPending = "true";

        const submitter = event.submitter;
        window.confirmAction({
            title: form.dataset.confirmTitle || "Confirm deletion",
            message: form.dataset.confirmMessage
        }).then(confirmed => {
            if (!confirmed) return;
            form.dataset.confirmBypass = "true";
            if (submitter) form.requestSubmit(submitter);
            else form.requestSubmit();
        }).catch(error => {
            console.error("The form could not be submitted because confirmation failed.", error);
            delete form.dataset.confirmBypass;
        }).finally(() => {
            delete form.dataset.confirmPending;
        });
    }, true);
})();
