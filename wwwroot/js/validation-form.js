(() => {
    const form = document.getElementById("validationForm");
    const department = document.getElementById("Department");
    const position = document.getElementById("Position");
    const rows = document.getElementById("taskRows");
    const roleMap = JSON.parse(document.getElementById("department-roles").textContent);
    const formOptions = JSON.parse(document.getElementById("tms-form-options")?.textContent || "{}");
    const configuredCustomFields = JSON.parse(document.getElementById("tms-custom-fields")?.textContent || "[]");
    const configuredCustomFieldsB = configuredCustomFields.filter(field => field.section === "B");
    const configuredFrequencies = Array.isArray(formOptions.frequencies) && formOptions.frequencies.length
        ? formOptions.frequencies.map(value => [value, value])
        : [["Daily", "Daily"], ["Weekly", "Weekly"], ["Monthly", "Monthly"], ["Quarterly", "Quarterly"], ["Per season (FS)", "Per season (FS)"], ["Per season (SS)", "Per season (SS)"], ["Semi-annual", "Semi-annual"], ["Annually", "Annually"]];
    const configuredWaitingCauses = Array.isArray(formOptions.waitingCauses) && formOptions.waitingCauses.length
        ? formOptions.waitingCauses.map(option => [option.label ?? option.value ?? option, option.value ?? option])
        : [["Approval", "A"], ["Missing / Awaiting Information", "B"], ["System Issue or Response", "C"], ["External Party (Customer / Vendor)", "D"], ["Other (Specify)", "E"], ["None", "N"]];
    const configuredWorkModes = Array.isArray(formOptions.workModes) && formOptions.workModes.length
        ? formOptions.workModes.map(value => [value, value])
        : [["Manual", "Manual"], ["System-assisted", "System-assisted"], ["Both", "Both"]];
    const configuredBasisOptions = Array.isArray(formOptions.basisOptions) && formOptions.basisOptions.length
        ? formOptions.basisOptions.map(value => [value, value])
        : [["System Report", "System Report"], ["Observed", "Observed"], ["Estimate", "Estimate"]];
    let taskCatalog = [];
    let taskCatalogLoaded = false;
    let taskCatalogUnavailable = false;
    const taskCatalogAbortController = new AbortController();
    const taskCatalogTimeout = window.setTimeout(() => taskCatalogAbortController.abort(), 10000);
    fetch(new URL("core-task-catalog.json", document.baseURI), { signal: taskCatalogAbortController.signal })
        .then(response => {
            if (!response.ok) throw new Error(`Task catalog request failed (${response.status}).`);
            return response.json();
        })
        .then(data => {
            if (!Array.isArray(data)) throw new Error("Task catalog has an invalid format.");
            taskCatalog = data;
        })
        .catch(error => {
            taskCatalogUnavailable = true;
            console.error("Could not load task catalog; enabling the fallback task option.", error);
        })
        .finally(() => {
            window.clearTimeout(taskCatalogTimeout);
            taskCatalogLoaded = true;
            updateTaskChoices();
        });

    const supervisorNameFields = [
        document.getElementById("SupervisorFirstName"),
        document.getElementById("SupervisorLastName")
    ].filter(Boolean);
    const titleCaseSupervisorName = field => {
        const start = field.selectionStart;
        const end = field.selectionEnd;
        field.value = field.value
            .toLowerCase()
            .replace(/(^|[ .'-])([a-z])/g, (_, separator, letter) => separator + letter.toUpperCase());
        field.setSelectionRange(start, end);
    };
    supervisorNameFields.forEach(field => field.addEventListener("input", () => titleCaseSupervisorName(field)));
    form.addEventListener("input", event => {
        const field = event.target;
        if (supervisorNameFields.includes(field)) return;
        if (!(field instanceof HTMLTextAreaElement) &&
            !(field instanceof HTMLInputElement && field.type === "text")) return;
        const start = field.selectionStart;
        const end = field.selectionEnd;
        field.value = field.value.replace(/(^\s*|\.\s+)([a-z])/g, (_, prefix, letter) => prefix + letter.toUpperCase());
        field.setSelectionRange(start, end);
    });

    const headcount = document.querySelector(".headcount-input");
    const validateHeadcount = () => {
        const value = Number(headcount.value);
        headcount.setCustomValidity(headcount.value.trim() && Number.isFinite(value) && (value < 0.5 || value % 0.5 !== 0)
            ? "Headcount must use 0.5 FTE increments."
            : "");
    };
    headcount?.addEventListener("input", validateHeadcount);
    headcount?.addEventListener("blur", () => {
        const value = Number(headcount.value);
        if (headcount.value.trim() !== "" && Number.isFinite(value)) {
            headcount.value = value.toFixed(1);
        }
        validateHeadcount();
    });
    document.querySelectorAll(".headcount-step").forEach(button => {
        button.addEventListener("click", () => {
            const current = Number(headcount.value) || 0;
            headcount.value = Math.max(0, current + Number(button.dataset.step)).toFixed(1);
            headcount.dispatchEvent(new Event("input", { bubbles: true }));
        });
    });

    const placeholderOption = label => {
        const option = new Option(label, "", true, true);
        option.disabled = true;
        option.hidden = true;
        return option;
    };
    const selectOptions = (name, values) =>
        `<select name="Rows[INDEX].${name}" id="Rows_INDEX__${name}" class="${name === "WaitingCause" ? "waiting-cause" : ""}" required aria-label="${name}">` +
        `<option value="" disabled selected hidden>Choose ${name.toLowerCase()}</option>${values.map(([label, value]) => `<option value="${value}">${label}</option>`).join("")}</select>`;
    const escapeHtml = value => String(value ?? "").replace(/[&<>"']/g, character => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[character]);
    const customFieldMarkup = field => {
        const name = `Rows[INDEX].CustomFields[${field.key}]`;
        const required = field.required ? "required" : "";
        if (field.fieldType === "dropdown") {
            const options = (field.options || []).map(option => `<option value="${escapeHtml(option)}">${escapeHtml(option)}</option>`).join("");
            return `<select name="${name}" id="Rows_INDEX__CustomFields_${escapeHtml(field.key)}" data-row-custom-field="${escapeHtml(field.key)}" ${required} aria-label="${escapeHtml(field.label)}"><option value="" disabled selected hidden>Choose ${escapeHtml(field.label)}</option>${options}</select>`;
        }
        const inputType = ["number", "date", "time"].includes(field.fieldType) ? field.fieldType : "text";
        return `<input type="${inputType}" name="${name}" id="Rows_INDEX__CustomFields_${escapeHtml(field.key)}" data-row-custom-field="${escapeHtml(field.key)}" ${required} placeholder="${escapeHtml(field.label)}" aria-label="${escapeHtml(field.label)}">`;
    };

    const timeRange = () =>
        '<td><div class="time-range-editor" data-time-range>' +
            '<input id="Rows_INDEX__StartTimePicker" class="time-picker" type="time" step="60" placeholder="Select start time" aria-label="Start time" required>' +
            '<input type="hidden" name="Rows[INDEX].StartTime" id="Rows_INDEX__StartTime" class="time-value"></div></td>' +
        '<td><div class="time-range-editor" data-time-range>' +
            '<input id="Rows_INDEX__EndTimePicker" class="time-picker" type="time" step="60" placeholder="Select end time" aria-label="End time" required>' +
            '<input type="hidden" name="Rows[INDEX].EndTime" id="Rows_INDEX__EndTime" class="time-value"></div>' +
            '<span class="field-error" data-time-error></span></td>';

    const percentInput = (name, label, min) =>
        `<div class="input-suffix compact-suffix"><input type="number" name="Rows[INDEX].${name}" id="Rows_INDEX__${name}" min="${min}" max="100" step="0.01" required aria-label="${label}" ><span>%</span></div>`;

    function rowMarkup(index) {
        const yesNo = [["Yes", "Yes"], ["No", "No"]];

        return `<tr class="task-row">
            <td><select name="Rows[INDEX].Task" id="Rows_INDEX__Task" class="core-task" required aria-label="Task or process"><option value="" disabled selected hidden>Choose a task or process</option></select><input name="Rows[INDEX].OtherTask" id="Rows_INDEX__OtherTask" class="other-task" maxlength="1000" aria-label="Specify other task" placeholder="Describe the other task" hidden></td>
            <td>${percentInput("TaskPercentage", "Task percentage", "1")}</td>
            <td>${selectOptions("Frequency", configuredFrequencies)}</td>
            <td><input type="number" name="Rows[INDEX].VolumePerDay" id="Rows_INDEX__VolumePerDay" min="1" step="1" placeholder="e.g., 100" required aria-label="Volume" ></td>
            <td><input type="number" class="average-hours-input" min="0.01" step="0.01" required aria-label="Average time in decimal hours" placeholder="Enter minutes; converts to hours"><input type="hidden" name="Rows[INDEX].AverageMinutes" id="Rows_INDEX__AverageMinutes"></td>
            ${timeRange()}
            <td>${percentInput("TeamPercentage", "Percentage of team performing", "1")}</td>
            <td>${selectOptions("LogMatch", yesNo)}</td>
            <td><input name="Rows[INDEX].Difference" id="Rows_INDEX__Difference" maxlength="1000" required aria-label="Difference or remarks" placeholder="Add a remark"></td>
            <td>${selectOptions("WaitingCause", configuredWaitingCauses)}<input name="Rows[INDEX].OtherCause" id="Rows_INDEX__OtherCause" class="other-cause" maxlength="300" aria-label="Specify other waiting cause" placeholder="Specify other" hidden></td>
            <td>${percentInput("ReworkPercentage", "Rework percentage", "1")}</td>
            <td>${selectOptions("WorkMode", configuredWorkModes)}</td>
            <td>${selectOptions("Basis", configuredBasisOptions)}</td>
            ${configuredCustomFieldsB.map(field => `<td>${customFieldMarkup(field)}</td>`).join("")}
            <td><button class="remove-row" type="button" aria-label="Remove task row">×</button></td>
        </tr>`.replaceAll("INDEX", String(index));
    }

    function setRowPlaceholders(row) {
        const placeholders = {
            TaskPercentage: "e.g., 25",
            VolumePerDay: "e.g., 100",
            AverageMinutes: "Enter minutes; converts to hours",
            TeamPercentage: "e.g., 50",
            ReworkPercentage: "e.g., 5"
        };
        for (const field of row.querySelectorAll("input")) {
            const property = field.name.split(".").at(-1);
            if (field.classList.contains("average-hours-input")) {
                field.placeholder = placeholders.AverageMinutes;
            } else if (placeholders[property]) {
                field.placeholder = placeholders[property];
            }
        }
    }

    function updateRoles() {
        const selectedRoles = [...(roleMap[department.value] || [])].sort((a, b) => a.localeCompare(b));
        const savedPosition = position.dataset.selectedPosition || "";
        position.replaceChildren(placeholderOption("Choose a position or role"));
        selectedRoles.forEach(role => position.add(new Option(role, role)));
        position.value = selectedRoles.includes(savedPosition) ? savedPosition : "";
        position.dataset.selectedPosition = "";
        updateTaskChoices();
    }

    function updateTaskChoices() {
        const catalogEntry = taskCatalog.find(item => item.position === position.value);
        const tasks = catalogEntry?.tasks || [];
        for (const select of form.querySelectorAll(".core-task")) {
            const oldValue = select.value || select.dataset.savedTask || "";
            select.replaceChildren(placeholderOption("Choose a task or process"));
            const options = [...tasks];
            if (oldValue && !options.includes(oldValue)) options.unshift(oldValue);
            if (!options.includes("Other task")) options.push("Other task");
            options.forEach(task => select.add(new Option(task, task)));
            if (options.includes(oldValue)) select.value = oldValue;
            select.disabled = !taskCatalogLoaded || !position.value;
            if (taskCatalogLoaded) select.dataset.savedTask = "";
            syncOtherTask(select);
        }
    }

    function syncOtherTask(select) {
        const field = select.closest("tr")?.querySelector(".other-task");
        if (!field) return;
        field.hidden = select.value !== "Other task";
        field.required = !field.hidden;
        if (field.hidden) field.value = "";
    }

    function updateTotals() {
        const taskPercents = [];
        const teamPercents = [];
        const reworkPercents = [];
        let volume = 0;
        let minutes = 0;
        let taskDurationMinutes = 0;
        let hasVolume = false;
        let hasMinutes = false;
        let hasTaskDuration = false;

        for (const row of rows.querySelectorAll(".task-row")) {
            const value = name => row.querySelector(`[name$=".${name}"]`)?.value.trim() ?? "";
            const number = name => Number.parseFloat(value(name));
            if (value("TaskPercentage")) taskPercents.push(number("TaskPercentage"));
            if (value("TeamPercentage")) teamPercents.push(number("TeamPercentage"));
            if (value("ReworkPercentage")) reworkPercents.push(number("ReworkPercentage"));
            if (value("VolumePerDay")) hasVolume = true;
            if (value("AverageMinutes")) hasMinutes = true;
            volume += number("VolumePerDay") || 0;
            minutes += number("AverageMinutes") || 0;
            const start = value("StartTime");
            const end = value("EndTime");
            if (start && end) {
                hasTaskDuration = true;
                taskDurationMinutes += Math.max(0, timeToMinutes(end) - timeToMinutes(start));
            }
        }

        const average = values => values.length
            ? `${(values.reduce((sum, value) => sum + value, 0) / values.length).toFixed(2).replace(/\.?0+$/, "")}%`
            : "—";
        document.getElementById("totalTaskPercent").textContent = average(taskPercents);
        document.getElementById("totalVolume").textContent = hasVolume ? String(volume) : "";
        document.getElementById("totalMinutes").textContent = hasMinutes ? `${(minutes / 60).toFixed(2)} hours` : "";
        const durationHours = taskDurationMinutes / 60;
        const hoursLabel = durationHours.toFixed(2);
        document.getElementById("totalTaskDuration").textContent = hasTaskDuration ? `${hoursLabel} ${durationHours === 1 ? "Hour" : "Hours"}` : "";
        document.getElementById("averageTeamPercent").textContent = average(teamPercents);
        document.getElementById("averageReworkPercent").textContent = average(reworkPercents);
    }

    function averageHoursField(row) {
        return row.querySelector(".average-hours-input");
    }

    function averageMinutesField(row) {
        return row.querySelector('[name$=".AverageMinutes"]');
    }

    function syncAverageMinutes(row) {
        const visible = averageHoursField(row);
        const hidden = averageMinutesField(row);
        if (!visible || !hidden || visible.value.trim() === "") {
            if (hidden && visible?.value.trim() === "") hidden.value = "";
            return;
        }

        const value = Number(visible.value);
        if (!Number.isFinite(value) || value < 0) return;
        hidden.value = visible.dataset.decimalHours === "true"
            ? (value * 60).toFixed(2)
            : value.toFixed(2);
    }

    function convertAverageToHours(row) {
        const visible = averageHoursField(row);
        const hidden = averageMinutesField(row);
        if (!visible || !hidden || visible.value.trim() === "") return;

        const minutes = Number(visible.value);
        if (!Number.isFinite(minutes) || minutes < 0) return;
        if (visible.dataset.decimalHours !== "true") {
            hidden.value = minutes.toFixed(2);
            visible.value = (minutes / 60).toFixed(2);
            visible.dataset.decimalHours = "true";
        } else {
            hidden.value = (Number(visible.value) * 60).toFixed(2);
        }
    }

    function convertAllAverageFields() {
        for (const row of rows.querySelectorAll(".task-row")) convertAverageToHours(row);
    }

    function syncOtherCause(row) {
        const cause = row.querySelector(".waiting-cause");
        const other = row.querySelector(".other-cause");
        if (!cause || !other) return;
        other.hidden = cause.value !== "Other (Specify)";
        other.required = !other.hidden;
        if (other.hidden) other.value = "";
    }

    function renumberRows() {
        [...rows.querySelectorAll(".task-row")].forEach((row, index) => {
            for (const field of row.querySelectorAll("[name]")) {
                field.name = field.name.replace(/Rows\[\d+\]/, `Rows[${index}]`);
                field.id = field.id.replace(/Rows_\d+__/, `Rows_${index}__`);
            }
        });
    }

    department.addEventListener("change", updateRoles);
    position.addEventListener("change", updateTaskChoices);
    document.getElementById("addRow").addEventListener("click", () => {
        const index = rows.querySelectorAll(".task-row").length;
        rows.insertAdjacentHTML("beforeend", rowMarkup(index));
        setRowPlaceholders(rows.lastElementChild);
        updateTaskChoices();
        updateTotals();
        rows.lastElementChild.querySelector(".core-task").focus({ preventScroll: true });
    });

    rows.addEventListener("click", async event => {
        const button = event.target.closest(".remove-row");
        if (!button) return;
        if (rows.querySelectorAll(".task-row").length <= 1) {
            button.setAttribute("aria-label", "At least one task row is required");
            return;
        }
        let confirmed;
        try {
            confirmed = await window.confirmAction({
                title: "Remove task row",
                message: "Are you sure you want to remove this task row?"
            });
        } catch (error) {
            showSaveMessage(error.message);
            return;
        }
        if (!confirmed) return;
        button.closest(".task-row").remove();
        renumberRows();
        updateTotals();
    });

    rows.addEventListener("change", event => {
        if (event.target.matches(".core-task")) syncOtherTask(event.target);
        if (event.target.matches(".waiting-cause")) syncOtherCause(event.target.closest(".task-row"));
        if (event.target.closest("[data-time-range]")) syncTimeRange(event.target.closest(".task-row"));
        updateTotals();
    });
    rows.addEventListener("input", updateTotals);
    rows.addEventListener("input", event => {
        if (event.target.matches(".average-hours-input")) {
            event.target.dataset.decimalHours = "false";
            const row = event.target.closest(".task-row");
            if (row) syncAverageMinutes(row);
        }
    });
    rows.addEventListener("focusout", event => {
        if (!event.target.matches(".average-hours-input")) return;
        const row = event.target.closest(".task-row");
        if (!row) return;
        if (event.target.dataset.decimalHours === "false") convertAverageToHours(row);
        updateTotals();
        scheduleDraft();
    });

    const isPercentageInput = field =>
        field instanceof HTMLInputElement && field.type === "number" && field.name.endsWith("Percentage");
    function validatePercentageInput(field, showMessage = true) {
        const hasValue = field.value.trim() !== "";
        const value = Number(field.value);
        const invalid = hasValue && (!Number.isFinite(value) || value < 1 || value > 100);
        const message = invalid ? "Enter a percentage from 1 to 100." : "";
        field.setCustomValidity(message);
        if (invalid) field.setAttribute("aria-invalid", "true");
        else field.removeAttribute("aria-invalid");

        const error = field.closest("td")?.querySelector(".field-error");
        if (error) {
            if (showMessage || !invalid) error.textContent = message;
            error.setAttribute("aria-live", "polite");
        }
    }
    rows.querySelectorAll('input[type="number"][name$="Percentage"]').forEach(field => validatePercentageInput(field, false));
    rows.addEventListener("input", event => {
        if (isPercentageInput(event.target)) validatePercentageInput(event.target);
    });
    rows.addEventListener("change", event => {
        if (isPercentageInput(event.target)) validatePercentageInput(event.target);
    });

    form.addEventListener("keydown", event => {
        const field = event.target;
        if (event.key === "Enter" && field.matches("input, select") && field.type !== "submit") {
            event.preventDefault();
            const fields = [...form.querySelectorAll("input:not([type=hidden]):not([type=button]):not([type=submit]), select, textarea")]
                .filter(item => !item.disabled && !item.hidden && item.offsetParent !== null);
            fields[fields.indexOf(field) + 1]?.focus({ preventScroll: true });
            return;
        }
        if (field.type === "number" &&
            (["e", "E", "+", "-"].includes(event.key) ||
                (event.key === "." && field.step === "1"))) {
            event.preventDefault();
        }
    });
    form.addEventListener("paste", event => {
        const field = event.target;
        if (field.type !== "number") return;
        const value = event.clipboardData?.getData("text").trim() ?? "";
        if (!/^\d*\.?\d*$/.test(value) || (field.step === "1" && value.includes("."))) {
            event.preventDefault();
        }
    });

    let messageTimeout;
    const validationSummary = form.querySelector(".validation-summary");
    if (validationSummary.classList.contains("is-visible")) {
        messageTimeout = setTimeout(() => {
            validationSummary.replaceChildren();
            validationSummary.classList.remove("is-visible");
        }, 10000);
    }
    function showSaveMessage(message) {
        const summary = validationSummary;
        summary.textContent = message;
        summary.classList.add("is-visible");
        clearTimeout(messageTimeout);
        messageTimeout = setTimeout(() => {
            summary.textContent = "";
            summary.classList.remove("is-visible");
        }, 10000);
    }

    let highlightInvalidFields = false;
    function updateInvalidFieldStyles() {
        if (!highlightInvalidFields) return;
        for (const field of form.querySelectorAll("input, select, textarea")) {
            if (field.type === "hidden") continue;
            const invalid = field.willValidate && !field.validity.valid;
            field.classList.toggle("invalid-field", invalid);
            field.closest(".input-suffix")?.classList.toggle("invalid-field", invalid);
        }
    }
    form.addEventListener("input", updateInvalidFieldStyles);
    form.addEventListener("change", updateInvalidFieldStyles);

    let submissionInProgress = false;
    form.addEventListener("submit", event => {
        if (submissionInProgress) {
            event.preventDefault();
            return;
        }
        highlightInvalidFields = true;
        convertAllAverageFields();
        for (const row of rows.querySelectorAll(".task-row")) syncTimeRange(row);
        if (!position.value) {
            event.preventDefault();
            showSaveMessage("Please choose a position or role before saving.");
            position.focus({ preventScroll: true });
            return;
        }
        if (!taskCatalogLoaded) {
            event.preventDefault();
            showSaveMessage("Task choices are still loading. Please wait a moment, then save again.");
            return;
        }
        rows.querySelectorAll('input[type="number"][name$="Percentage"]').forEach(field => validatePercentageInput(field, true));
        updateInvalidFieldStyles();
        if (!form.checkValidity()) {
            event.preventDefault();
            const summary = form.querySelector(".validation-summary");
            showSaveMessage("Please fill all fields");
            summary.focus({ preventScroll: true });
            return;
        }
        submissionInProgress = true;
    });

    const token = form.querySelector('input[name="__RequestVerificationToken"]')?.value;
    const draftStatus = document.getElementById("draftStatus");
    let draftTimeout;
    let draftAuditTimer;
    let draftAuditRequested = false;
    let savingDraft = false;
    let draftDirty = false;
    let activeDraftSave = Promise.resolve(false);

    function localFieldKey(field) {
        const row = field.closest(".task-row");
        if (row) {
            const rowIndex = [...rows.querySelectorAll(".task-row")].indexOf(row);
            const property = field.name?.split(".").at(-1)
                || (field.classList.contains("average-hours-input") ? "AverageHours" : field.id);
            return property ? `row:${rowIndex}:${property}` : "";
        }
        return field.id || field.name ? `field:${field.id || field.name}` : "";
    }

    function captureLocalDraft() {
        const values = {};
        for (const field of form.querySelectorAll("input, select, textarea")) {
            if (field.name === "__RequestVerificationToken") continue;
            const key = localFieldKey(field);
            if (!key) continue;
            values[key] = {
                value: field.value,
                checked: field.type === "checkbox" || field.type === "radio" ? field.checked : undefined
            };
        }
        return { rowCount: rows.querySelectorAll(".task-row").length, values };
    }

    function saveLocalDraft() {
        window.MadisonDraftRecovery?.save(form, captureLocalDraft());
    }

    function restoreLocalDraft(saved) {
        if (!saved?.values) return false;
        const savedRowCount = Math.max(1, Number(saved.rowCount) || 1);
        while (rows.querySelectorAll(".task-row").length < savedRowCount) {
            const index = rows.querySelectorAll(".task-row").length;
            rows.insertAdjacentHTML("beforeend", rowMarkup(index));
            setRowPlaceholders(rows.lastElementChild);
        }
        while (rows.querySelectorAll(".task-row").length > savedRowCount) {
            rows.lastElementChild.remove();
        }
        renumberRows();

        position.dataset.selectedPosition = saved.values["field:Position"]?.value || "";
        updateRoles();
        for (const field of form.querySelectorAll("input, select, textarea")) {
            const savedValue = saved.values[localFieldKey(field)];
            if (!savedValue) continue;
            if (field.type === "checkbox" || field.type === "radio") field.checked = Boolean(savedValue.checked);
            else field.value = savedValue.value ?? "";
        }
        for (const row of rows.querySelectorAll(".task-row")) {
            syncOtherTask(row.querySelector(".core-task"));
            syncOtherCause(row);
            syncAverageMinutes(row);
            syncTimeRange(row);
        }
        updateTaskChoices();
        updateTotals();
        return true;
    }

    const saveDraft = (auditAfterIdle = false) => {
        if (!form.dataset.draftUrl) return Promise.resolve(false);
        if (savingDraft) {
            draftDirty = true;
            if (auditAfterIdle) draftAuditRequested = true;
            return activeDraftSave;
        }
        const shouldAudit = auditAfterIdle || draftAuditRequested;
        draftAuditRequested = false;
        savingDraft = true;
        activeDraftSave = (async () => {
            let succeeded = true;
            let lastDraftErrorMessage = "";
            do {
                draftDirty = false;
                for (const row of rows.querySelectorAll(".task-row")) syncTimeRange(row);
                const data = new FormData(form);
                for (const select of form.querySelectorAll(".core-task:disabled")) {
                    if (!data.has(select.name)) data.append(select.name, select.dataset.savedTask || select.value || "");
                }
                try {
                    draftStatus && (draftStatus.textContent = "Saving draft to your account…");
                    for (let attempt = 0; attempt < 3; attempt++) {
                        try {
                            const response = await fetch(form.dataset.draftUrl, {
                                method: "POST",
                                keepalive: true,
                                headers: {
                                    "Content-Type": "application/x-www-form-urlencoded;charset=UTF-8",
                                    "RequestVerificationToken": token || "",
                                    ...(shouldAudit ? { "X-Draft-Audit": "idle" } : {})
                                },
                                body: new URLSearchParams(data)
                            });
                            if (!response.ok) {
                                let serverMessage = "";
                                try {
                                    const responseBody = await response.json();
                                    serverMessage = responseBody?.message || "";
                                } catch (_) {
                                    // Some error responses are plain text or empty.
                                }
                                if (serverMessage) {
                                    lastDraftErrorMessage = serverMessage;
                                } else if (response.status === 400) {
                                    lastDraftErrorMessage = "Draft could not be saved because the account has no valid assigned department.";
                                } else if (response.status === 401 || response.status === 403) {
                                    lastDraftErrorMessage = "Draft could not be saved because the session has expired. Sign in again and continue editing.";
                                } else {
                                    lastDraftErrorMessage = `Draft save failed (${response.status}).`;
                                }
                                throw new Error(lastDraftErrorMessage);
                            }
                            succeeded = true;
                            draftStatus && (draftStatus.textContent = "Draft saved to your account. You can log out or close this window and continue editing it later.");
                            break;
                        } catch (error) {
                            succeeded = false;
                            if (attempt < 2)
                                await new Promise(resolve => window.setTimeout(resolve, 300 * (attempt + 1)));
                        }
                    }
                    if (!succeeded) {
                        draftStatus && (draftStatus.textContent = lastDraftErrorMessage || "Draft could not be saved. It will retry when you continue editing.");
                        console.warn("Draft autosave failed after three attempts.");
                    }
                } catch (error) {
                    succeeded = false;
                    draftStatus && (draftStatus.textContent = lastDraftErrorMessage || "Draft could not be saved. It will retry when you continue editing.");
                    console.warn("Draft autosave failed.", error);
                }
            } while (draftDirty && succeeded);
            return succeeded;
        })().finally(() => {
            savingDraft = false;
            if (draftAuditRequested) void saveDraft(true);
        });
        return activeDraftSave;
    };
    const scheduleDraft = () => {
        draftDirty = true;
        clearTimeout(draftTimeout);
        clearTimeout(draftAuditTimer);
        saveLocalDraft();
        draftTimeout = setTimeout(saveDraft, 700);
        draftAuditTimer = setTimeout(() => { void saveDraft(true); }, 60000);
    };
    window.addEventListener("pagehide", () => {
        if (submissionInProgress || !form.dataset.draftUrl || (!draftDirty && !savingDraft)) return;
        clearTimeout(draftTimeout);
        clearTimeout(draftAuditTimer);
        saveLocalDraft();
        void saveDraft();
    });
    form.addEventListener("input", scheduleDraft);
    form.addEventListener("change", scheduleDraft);
    document.getElementById("addRow").addEventListener("click", scheduleDraft);
    rows.addEventListener("click", event => {
        if (event.target.closest(".remove-row")) scheduleDraft();
    });

    const logoutForm = document.getElementById("logoutForm");
    logoutForm?.addEventListener("submit", async event => {
        event.preventDefault();
        clearTimeout(draftTimeout);
        clearTimeout(draftAuditTimer);
        if (form.dataset.draftUrl) {
            saveLocalDraft();
            if (draftDirty || savingDraft) await saveDraft();
        }
        HTMLFormElement.prototype.submit.call(logoutForm);
    });
    form.addEventListener("submit", event => {
        if (!form.checkValidity()) return;
        clearTimeout(draftTimeout);
        clearTimeout(draftAuditTimer);
        convertAllAverageFields();
        for (const row of rows.querySelectorAll(".task-row")) syncTimeRange(row);
    });

    taskCatalogRequest.then(() => {
        if (form.dataset.draftUrl && restoreLocalDraft(window.MadisonDraftRecovery?.load(form))) {
            draftStatus.textContent = "Your latest local draft backup was restored and will be saved to your account.";
            void saveDraft();
        }
    });

    function timeToMinutes(value) {
        const [hour, minute] = value.split(":").map(Number);
        return hour * 60 + minute;
    }

    function syncTimeRange(row) {
        const pickers = [...row.querySelectorAll(".time-picker")];
        if (pickers.length !== 2) return;
        const startValue = pickers[0]?.value || "";
        const endValue = pickers[1]?.value || "";
        const values = row.querySelectorAll(".time-value");
        if (values.length !== 2) return;
        values[0].value = startValue;
        values[1].value = endValue;

        const endInput = pickers[1];
        const error = row.querySelector("[data-time-error]");
        const invalidRange = Boolean(startValue && endValue && endValue <= startValue);
        endInput.setCustomValidity(invalidRange ? "End time must be later than start time." : "");
        error.textContent = invalidRange ? "End time must be later than start time." : "";
    }

    function initializeTimeRange(row) {
        const values = [...row.querySelectorAll(".time-value")];
        const pickers = [...row.querySelectorAll(".time-picker")];
        if (values.length !== 2 || pickers.length !== 2) return;

        values.forEach((input, index) => {
            const match = /^(\d{2}):(\d{2})/.exec(input.value);
            if (!match) return;
            pickers[index].value = match[1] + ":" + match[2];
        });
    }

    for (const row of rows.querySelectorAll(".task-row")) initializeTimeRange(row);
    for (const row of rows.querySelectorAll(".task-row")) setRowPlaceholders(row);
    for (const row of rows.querySelectorAll(".task-row")) syncAverageMinutes(row);
    for (const row of rows.querySelectorAll(".task-row")) syncOtherCause(row);
    for (const row of rows.querySelectorAll(".task-row")) syncTimeRange(row);
    rows.querySelectorAll(".core-task").forEach(select => select.disabled = true);
    updateRoles();
    updateTotals();
})();
