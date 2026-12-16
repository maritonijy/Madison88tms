(() => {
    "use strict";

    for (const form of document.querySelectorAll(".form-preview-mode form")) {
        form.addEventListener("submit", event => event.preventDefault());
        for (const select of form.querySelectorAll("select")) {
            // Keep selects enabled so administrators can open them and inspect
            // every configured option in the preview.
            select.disabled = false;
        }

        for (const input of form.querySelectorAll("input, textarea")) {
            if (input.type === "hidden") continue;

            if (["checkbox", "radio", "file"].includes(input.type)) {
                input.disabled = true;
            } else {
                input.readOnly = true;
            }
        }

        for (const button of form.querySelectorAll("button, input[type=submit], input[type=button]")) {
            button.disabled = true;
        }
    }

    for (const link of document.querySelectorAll(".form-preview-mode a:not([data-preview-navigation='true']):not([data-record-navigation='true'])")) {
        link.addEventListener("click", event => event.preventDefault());
    }
})();
