(() => {
    const form = document.getElementById("employeeResearchForm");
    const employeeFirstName = document.getElementById("employeeFirstName");
    const employeeLastName = document.getElementById("employeeLastName");
    const department = document.getElementById("departmentTeam");
    const position = document.getElementById("positionRole");
    const rows = document.getElementById("activityRows");
    const roleMap = JSON.parse(document.getElementById("department-roles").textContent);
    const formOptions = JSON.parse(document.getElementById("tms-form-options")?.textContent || "{}");
    const configuredCustomFields = JSON.parse(document.getElementById("tms-custom-fields")?.textContent || "[]");
    const configuredCustomFieldsB = configuredCustomFields.filter(field => field.section === "B");
    const configuredFrequencies = Array.isArray(formOptions.frequencies) && formOptions.frequencies.length
        ? formOptions.frequencies
        : ["Daily", "Weekly", "Monthly", "Quarterly", "Per season (FS)", "Per season (SS)", "Semi-annual", "Annually"];
    const configuredWorkModes = Array.isArray(formOptions.workModes) && formOptions.workModes.length
        ? formOptions.workModes
        : ["Manual", "System-assisted", "Both"];
    const configuredDelayCauses = Array.isArray(formOptions.waitingCauses) && formOptions.waitingCauses.length
        ? formOptions.waitingCauses.map(option => ({
            value: option.value ?? option,
            label: option.label ?? option.value ?? option
        }))
        : [
            { value: "A", label: "Approval" },
            { value: "B", label: "Missing / awaiting information" },
            { value: "C", label: "System issue or response" },
            { value: "D", label: "External party (customer / vendor)" },
            { value: "E", label: "Other (specify)" },
            { value: "N", label: "None" }
        ];
    const activityMessage = document.getElementById("activityMessage");
    const draftStatus = document.getElementById("draftStatus");
    const draftToken = form.querySelector('input[name="__RequestVerificationToken"]')?.value || "";
    let taskCatalog = [];
    let taskCatalogLoaded = false;
    let draftTimer;
    let draftAuditTimer;
    let draftAuditRequested = false;
    let draftQueue = Promise.resolve(true);
    let feedbackDialog;
    let feedbackTimer;

    function showFormFeedback(title, text, kind = "error", duration = 2000) {
        if (!feedbackDialog) {
            feedbackDialog = document.createElement("dialog");
            feedbackDialog.className = "form-feedback-dialog";
            feedbackDialog.setAttribute("aria-live", "assertive");
            document.body.append(feedbackDialog);
        }

        clearTimeout(feedbackTimer);
        feedbackDialog.className = `form-feedback-dialog form-feedback-${kind}`;
        feedbackDialog.innerHTML = `<div class="form-feedback-content"><p>${escapeHtml(text)}</p></div>`;
        if (!feedbackDialog.open && typeof feedbackDialog.showModal === "function") feedbackDialog.showModal();
        else feedbackDialog.setAttribute("open", "");
        feedbackTimer = window.setTimeout(() => {
            if (feedbackDialog?.open) feedbackDialog.close();
            else feedbackDialog?.removeAttribute("open");
        }, duration);
    }

    const taskCatalogAbortController = new AbortController();
    const taskCatalogTimeout = window.setTimeout(() => taskCatalogAbortController.abort(), 10000);
    const taskCatalogRequest = fetch(new URL("core-task-catalog.json", document.baseURI), {
        signal: taskCatalogAbortController.signal
    })
        .then(response => {
            if (!response.ok) throw new Error("Task list could not be loaded.");
            return response.json();
        })
        .then(items => {
            if (!Array.isArray(items)) throw new Error("Task list has an invalid format.");
            taskCatalog = items;
        })
        .catch(error => {
            console.error("Could not load the employee task list.", error);
        })
        .finally(() => {
            window.clearTimeout(taskCatalogTimeout);
            taskCatalogLoaded = true;
            if (position.value) updateTaskChoices();
        });

    const escapeHtml = value => String(value ?? "").replace(/[&<>"']/g, character => ({
        "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[character]);
    const decimalHours = value => {
        const hours = Number(value);
        return Number.isFinite(hours) ? hours.toFixed(2) : "";
    };
    const delayCauseLabels = Object.fromEntries(configuredDelayCauses.map(option => [option.value, option.label]));
    const formatTime12Hour = value => {
        const match = /^(\d{1,2}):(\d{2})/.exec(String(value || ""));
        if (!match) return value || "";
        const hour = Number(match[1]);
        return `${hour % 12 || 12}:${match[2]} ${hour >= 12 ? "PM" : "AM"}`;
    };
    const fileToken = value => String(value || "").trim().replace(/[^a-z0-9]+/gi, "_").replace(/^_+|_+$/g, "") || "Unknown";
    const respondentSurname = value => {
        const surname = String(value || "").trim().split(/\s+/).at(-1) || "Unknown";
        return fileToken(surname.charAt(0).toUpperCase() + surname.slice(1).toLowerCase());
    };
    const selectOptions = (values, placeholder) => `<option value="" disabled hidden selected>${placeholder}</option>${values.map(value => `<option value="${escapeHtml(value)}">${escapeHtml(value)}</option>`).join("")}`;
    const customFieldMarkup = (field, prefix, value = "") => {
        const name = `${prefix}.CustomFields[${field.key}]`;
        const required = field.required ? "required" : "";
        if (field.fieldType === "dropdown") {
            const options = (field.options || []).map(option => `<option value="${escapeHtml(option)}" ${String(option) === String(value) ? "selected" : ""}>${escapeHtml(option)}</option>`).join("");
            return `<select name="${name}" data-row-custom-field="${escapeHtml(field.key)}" ${required} aria-label="${escapeHtml(field.label)}"><option value="" disabled hidden ${value ? "" : "selected"}>Choose ${escapeHtml(field.label)}</option>${options}</select>`;
        }
        const inputType = ["number", "date", "time"].includes(field.fieldType) ? field.fieldType : "text";
        return `<input type="${inputType}" name="${name}" value="${escapeHtml(value)}" data-row-custom-field="${escapeHtml(field.key)}" ${required} placeholder="${escapeHtml(field.label)}" aria-label="${escapeHtml(field.label)}">`;
    };
    const delayCauseOptions = () => configuredDelayCauses
        .map(option => `<option value="${escapeHtml(option.value)}">${escapeHtml(option.label)}</option>`)
        .join("");
    const savedDateToken = () => {
        const date = new Date();
        return `${date.getFullYear()}${String(date.getMonth() + 1).padStart(2, "0")}${String(date.getDate()).padStart(2, "0")}`;
    };
    const allRows = () => [...rows.querySelectorAll("tr.activity-row")];
    const combinedEmployeeName = () => [employeeFirstName?.value, employeeLastName?.value]
        .map(value => String(value || "").trim())
        .filter(Boolean)
        .join(" ");

    function restoreLegacyName(name) {
        const normalized = String(name || "").trim();
        if (!normalized || employeeFirstName?.value || employeeLastName?.value) return;
        const parts = normalized.split(/\s+/);
        if (parts.length > 1) {
            employeeFirstName.value = parts.slice(0, -1).join(" ");
            employeeLastName.value = parts.at(-1);
        } else {
            employeeFirstName.value = normalized;
        }
    }

    function updatePositions(savedPosition = "") {
        const options = roleMap[department.value] || [];
        const placeholder = new Option("Choose a position or role", "", true, true);
        placeholder.disabled = true;
        placeholder.hidden = true;
        position.replaceChildren(placeholder);
        [...options].sort((left, right) => left.localeCompare(right)).forEach(role => position.add(new Option(role, role)));
        position.disabled = options.length === 0;
        position.value = options.includes(savedPosition) ? savedPosition : "";
        updateTaskChoices();
    }

    function titleCaseName(value) {
        return value.trim().toLocaleLowerCase().replace(/(^|[\s'’-])(\p{L})/gu,
            (_, separator, letter) => separator + letter.toLocaleUpperCase());
    }

    function taskOptionsMarkup(selectedTask = "") {
        const catalogEntry = taskCatalog.find(item => item.position === position.value);
        const tasks = catalogEntry?.tasks || [];
        const choices = [...tasks];
        if (selectedTask && !choices.includes(selectedTask) && selectedTask !== "Other task") choices.unshift(selectedTask);
        return `<option value="" disabled hidden selected>Choose a core task</option>${choices.map(task => `<option value="${escapeHtml(task)}">${escapeHtml(task)}</option>`).join("")}<option value="Other task">Other task</option>`;
    }

    function updateTaskChoices() {
        for (const select of rows.querySelectorAll(".task-select")) {
            const selected = select.value || select.dataset.savedTask || "";
            select.innerHTML = taskOptionsMarkup(selected);
            select.value = selected === "Other task" || [...select.options].some(option => option.value === selected) ? selected : "";
            select.disabled = !taskCatalogLoaded || !position.value;
            toggleOtherTask(select);
        }
    }

    function rowMarkup(index, initial = {}) {
        const prefix = `activities[${index}]`;
        return `<tr class="activity-row">
            <td><select class="task-select" name="${prefix}.Task" required aria-label="Core task">${taskOptionsMarkup(initial.task || "")}</select><input class="other-task" name="${prefix}.OtherTask" maxlength="1000" placeholder="Describe the other task" aria-label="Specify other task" hidden></td>
            <td><input type="time" class="start-time" name="${prefix}.StartTime" placeholder="Select a start time" required aria-label="Start time"></td>
            <td><input type="time" class="end-time" name="${prefix}.EndTime" placeholder="Select an end time" required aria-label="End time"></td>
            <td><select name="${prefix}.Frequency" required aria-label="Frequency">${selectOptions(configuredFrequencies, "Choose frequency")}</select></td>
            <td><input type="number" name="${prefix}.Volume" min="0" step="1" placeholder="Enter volume" required aria-label="Volume"></td>
            <td><input type="number" class="duration-hours" name="${prefix}.DurationMinutes" min="0" step="0.01" placeholder="Calculated from times" readonly required aria-label="Duration in decimal hours"></td>
            <td><input type="number" class="waiting-hours" name="${prefix}.WaitingMinutes" min="0" step="0.01" placeholder="Enter minutes; converts to hours" required aria-label="Waiting or delay in decimal hours"></td>
            <td><select class="delay-cause" name="${prefix}.DelayCause" required aria-label="Delay cause"><option value="" disabled hidden selected>Choose cause</option>${delayCauseOptions()}</select><input class="other-delay" name="${prefix}.OtherDelayCause" placeholder="Specify other cause" aria-label="Specify other delay cause" hidden></td>
            <td><input class="active-hours" name="${prefix}.ActiveMinutes" placeholder="Calculated automatically" readonly aria-label="Active time in decimal hours"></td>
            <td><input class="average-hours" name="${prefix}.AverageActiveMinutes" placeholder="Calculated automatically" readonly aria-label="Average active time per transaction in decimal hours"></td>
            <td><input class="system-input" name="${prefix}.SystemUsed" required placeholder="N/A if none" aria-label="System or tool used"></td>
            <td><select name="${prefix}.WorkMode" required aria-label="Work mode">${selectOptions(configuredWorkModes, "Choose work mode")}</select></td>
            ${configuredCustomFieldsB.map(field => `<td>${customFieldMarkup(field, prefix, initial.customFields?.[field.key] || "")}</td>`).join("")}
            <td><button type="button" class="remove-activity" aria-label="Remove activity row">×</button></td>
        </tr>`;
    }

    function addRow(initial = {}) {
        const index = allRows().length;
        rows.insertAdjacentHTML("beforeend", rowMarkup(index, initial));
        const row = rows.lastElementChild;
        for (const [key, selector] of Object.entries({
            startTime: ".start-time", endTime: ".end-time", frequency: '[name$=".Frequency"]',
            volume: '[name$=".Volume"]', waitingHours: ".waiting-hours", delayCause: ".delay-cause",
            otherDelayCause: ".other-delay", systemUsed: ".system-input", workMode: '[name$=".WorkMode"]'
        })) {
            const field = row.querySelector(selector);
            if (field && initial[key] !== undefined) {
                field.value = key === "waitingHours" && initial[key] !== ""
                    ? Number(initial[key] || 0).toFixed(2)
                    : initial[key];
            }
        }
        if (initial.waitingHours !== undefined && initial.waitingHours !== "")
            row.querySelector(".waiting-hours").dataset.decimalHours = "true";
        updateTaskChoices();
        const task = row.querySelector(".task-select");
        if (initial.task) task.dataset.savedTask = initial.task;
        task.value = initial.task || "";
        if (initial.otherTask) row.querySelector(".other-task").value = initial.otherTask;
        if (initial.otherDelayCause) row.querySelector(".other-delay").value = initial.otherDelayCause;
        toggleOtherTask(task);
        toggleOtherDelay(row.querySelector(".delay-cause"));
        recalculate(row);
        return row;
    }

    function toggleOtherTask(select) {
        const field = select.closest("tr")?.querySelector(".other-task");
        if (!field) return;
        field.hidden = select.value !== "Other task";
        field.required = !field.hidden;
        if (field.hidden) field.value = "";
    }

    function toggleOtherDelay(select) {
        const field = select.closest("tr")?.querySelector(".other-delay");
        if (!field) return;
        field.hidden = select.value !== "E";
        field.required = !field.hidden;
        if (field.hidden) field.value = "";
    }

    function recalculate(row) {
        const start = row.querySelector(".start-time").value;
        const end = row.querySelector(".end-time").value;
        let durationMinutes = 0;
        if (start && end) {
            const toMinutes = value => {
                const [hour, minute] = value.split(":").map(Number);
                return hour * 60 + minute;
            };
            let elapsed = toMinutes(end) - toMinutes(start);
            if (elapsed < 0) elapsed += 24 * 60;
            durationMinutes = elapsed;
        }
        const durationField = row.querySelector(".duration-hours");
        durationField.value = start && end ? (durationMinutes / 60).toFixed(2) : "";
        durationField.dataset.minutes = String(durationMinutes);
        durationField.setCustomValidity(start && end && durationMinutes <= 0 ? "End time must be after start time." : "");
        const waitingField = row.querySelector(".waiting-hours");
        const waiting = waitingMinutes(waitingField);
        const exceedsDuration = waitingField.value !== "" && waiting > durationMinutes;
        waitingField.setCustomValidity(exceedsDuration ? "Waiting time cannot exceed duration." : "");
        const active = Math.max(durationMinutes - waiting, 0);
        const activeField = row.querySelector(".active-hours");
        activeField.value = durationField.value === "" ? "" : (active / 60).toFixed(2);
        activeField.dataset.minutes = String(active);
        const volume = Number(row.querySelector('[name$=".Volume"]').value) || 0;
        const averageField = row.querySelector(".average-hours");
        averageField.value = durationField.value === "" ? "" : (volume ? active / volume / 60 : 0).toFixed(2);
        averageField.dataset.minutes = String(volume ? active / volume : 0);
        updateTotals();
        if (exceedsDuration) activityMessage.textContent = "Waiting / delay time cannot exceed the activity duration.";
        else if (!allRows().some(item => item.querySelector(".waiting-hours").validity.customError)) activityMessage.textContent = "";
    }

    function formatTimeTotal(minutes) {
        return `${(Number(minutes || 0) / 60).toFixed(2)} hours`;
    }

    function updateTotals() {
        const totals = { volume: 0, duration: 0, waiting: 0, active: 0, hasDuration: false, hasWaiting: false, hasActive: false, hasAverage: false };
        for (const row of allRows()) {
            totals.volume += Number(row.querySelector('[name$=".Volume"]').value) || 0;
            const durationField = row.querySelector(".duration-hours");
            const waitingField = row.querySelector(".waiting-hours");
            const activeField = row.querySelector(".active-hours");
            const averageField = row.querySelector(".average-hours");
            totals.hasDuration ||= durationField.value !== "";
            totals.hasWaiting ||= waitingField.value !== "";
            totals.hasActive ||= activeField.value !== "";
            totals.hasAverage ||= averageField.value !== "";
            totals.duration += Number(durationField.dataset.minutes) || 0;
            totals.waiting += waitingMinutes(waitingField);
            totals.active += Number(activeField.dataset.minutes) || 0;
        }
        document.getElementById("totalVolume").textContent = String(totals.volume);
        document.getElementById("totalDuration").textContent = totals.hasDuration ? formatTimeTotal(totals.duration) : "";
        document.getElementById("totalWaiting").textContent = totals.hasWaiting ? formatTimeTotal(totals.waiting) : "";
        document.getElementById("totalActive").textContent = totals.hasActive ? formatTimeTotal(totals.active) : "";
        document.getElementById("totalAverage").textContent = totals.hasAverage
            ? formatTimeTotal(totals.volume ? totals.active / totals.volume : 0)
            : "";
        if (!allRows().some(row => row.querySelector(".waiting-hours").validity.customError))
            activityMessage.textContent = "";
        return totals;
    }

    function waitingMinutes(field) {
        const value = Number(field?.value) || 0;
        return field?.dataset.decimalHours === "true" ? value * 60 : value;
    }

    function convertWaitingToHours(field) {
        if (!field || field.value === "" || field.dataset.decimalHours === "true") return;
        const minutes = Number(field.value);
        if (!Number.isFinite(minutes) || minutes < 0) return;
        field.value = (minutes / 60).toFixed(2);
        field.dataset.decimalHours = "true";
    }

    function collectData() {
        const fields = {
            employeeName: combinedEmployeeName(),
            employeeFirstName: employeeFirstName.value,
            employeeLastName: employeeLastName.value,
            departmentTeam: department.value,
            positionRole: position.value,
            immediateSupervisor: document.getElementById("immediateSupervisor").value,
            studyDate: document.getElementById("studyDate").value,
            totalWorkingHours: document.getElementById("totalWorkingHours").value
        };
        const activities = allRows().map(row => Object.fromEntries([
            ["task", row.querySelector(".task-select").value], ["otherTask", row.querySelector(".other-task").value],
            ["startTime", row.querySelector(".start-time").value], ["endTime", row.querySelector(".end-time").value],
            ["frequency", row.querySelector('[name$=".Frequency"]').value], ["volume", row.querySelector('[name$=".Volume"]').value],
            ["durationHours", ((Number(row.querySelector(".duration-hours").dataset.minutes) / 60) || 0).toFixed(2)],
            ["waitingHours", ((waitingMinutes(row.querySelector(".waiting-hours")) / 60) || 0).toFixed(2)],
            ["delayCause", row.querySelector(".delay-cause").value], ["otherDelayCause", row.querySelector(".other-delay").value],
            ["activeHours", ((Number(row.querySelector(".active-hours").dataset.minutes) / 60) || 0).toFixed(2)],
            ["averageActiveHours", ((Number(row.querySelector(".average-hours").dataset.minutes) / 60) || 0).toFixed(2)],
            ["systemUsed", row.querySelector(".system-input").value], ["workMode", row.querySelector('[name$=".WorkMode"]').value],
            ["customFields", Object.fromEntries([...row.querySelectorAll("[data-row-custom-field]")]
                .map(field => [field.dataset.rowCustomField, field.value]))]
        ]));
        const answers = [...form.querySelectorAll('textarea[name="answers"]')].map(field => field.value);
        const customFields = Object.fromEntries([...form.querySelectorAll("[data-custom-field]")]
            .map(field => [field.dataset.customField, field.value]));
        return { fields, activities, answers, customFields };
    }

    function saveLocalDraft() {
        window.MadisonDraftRecovery?.save(form, collectData());
    }

    function restoreDraft(saved) {
        try {
            if (!saved) return null;
            for (const [id, value] of Object.entries(saved.fields || {})) {
                if (id === "departmentTeam") continue;
                const field = document.getElementById(id);
                if (field) field.value = id === "totalWorkingHours" && value !== "" && Number.isFinite(Number(value))
                    ? Number(value).toFixed(2)
                    : value;
            }
            restoreLegacyName(saved.fields?.employeeName);
            rows.replaceChildren();
            (saved.activities?.length ? saved.activities : [{}]).forEach(activity => addRow(activity));
            form.querySelectorAll('textarea[name="answers"]').forEach((field, index) => field.value = saved.answers?.[index] || "");
            for (const [key, value] of Object.entries(saved.customFields || {})) {
                const field = [...form.querySelectorAll("[data-custom-field]")]
                    .find(item => item.dataset.customField === key);
                if (field) field.value = value ?? "";
            }
            return saved;
        } catch (error) {
            console.warn("Could not restore the employee draft.", error);
            return null;
        }
    }

    function restoreSectionA(saved) {
        if (!saved) return false;
        const sectionAIds = [
            "employeeFirstName",
            "employeeLastName",
            "positionRole",
            "immediateSupervisor"
        ];
        for (const id of sectionAIds) {
            const value = saved.fields?.[id];
            const field = document.getElementById(id);
            if (field && value !== undefined) field.value = value;
        }
        restoreLegacyName(saved.fields?.employeeName);
        for (const [key, value] of Object.entries(saved.customFields || {})) {
            const field = [...form.querySelectorAll("[data-custom-field]")]
                .find(item => item.dataset.customField === key);
            if (field) field.value = value ?? "";
        }
        return true;
    }

    function saveDraft(auditAfterIdle = false) {
        if (!form.dataset.draftUrl) return Promise.resolve(false);
        const shouldAudit = auditAfterIdle || draftAuditRequested;
        draftAuditRequested = false;
        const payload = JSON.stringify(collectData());
        draftStatus.textContent = "Saving draft to your account…";
        draftQueue = draftQueue.catch(() => false).then(async () => {
            let lastError;
            try {
                for (let attempt = 0; attempt < 3; attempt++) {
                    try {
                        const response = await fetch(form.dataset.draftUrl, {
                            method: "POST",
                        keepalive: true,
                            headers: {
                                "Content-Type": "application/json",
                                "RequestVerificationToken": draftToken,
                                ...(shouldAudit ? { "X-Draft-Audit": "idle" } : {})
                            },
                            body: payload
                        });
                        if (!response.ok) throw new Error(`Draft save failed (${response.status}).`);
                        draftStatus.textContent = "Draft saved to your account. You can log out or close this window and continue editing it later.";
                        return true;
                    } catch (error) {
                        lastError = error;
                        if (attempt < 2)
                            await new Promise(resolve => window.setTimeout(resolve, 300 * (attempt + 1)));
                    }
                }
                throw lastError || new Error("Draft save failed.");
            } catch (error) {
                draftStatus.textContent = "Draft could not be saved. Your current entries remain on this page.";
                console.warn("Could not save the employee draft.", error);
                return false;
            }
        });
        return draftQueue;
    }

    async function saveCompletedRecord(saveAs) {
        const url = new URL(form.dataset.saveUrl, window.location.origin);
        if (!saveAs && form.dataset.submissionId) url.searchParams.set("id", form.dataset.submissionId);
        const response = await fetch(url, {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                "RequestVerificationToken": draftToken
            },
            body: JSON.stringify(collectData())
        });
        const result = await response.json().catch(() => ({}));
        if (!response.ok) throw new Error(result.message || "The form could not be saved. Check your connection and try again.");
        if (!saveAs && result.id) form.dataset.submissionId = result.id;
    }

    function scheduleDraft() {
        if (!form.dataset.draftUrl) return;
        saveLocalDraft();
        draftStatus.textContent = "Saving draft to your account…";
        clearTimeout(draftTimer);
        clearTimeout(draftAuditTimer);
        draftTimer = setTimeout(() => { void saveDraft(); }, 500);
        draftAuditTimer = setTimeout(() => { void saveDraft(true); }, 60000);
    }

    function buildReportHtml() {
        const data = collectData();
        data.activities.forEach(activity => {
            activity.delayCause = delayCauseLabels[activity.delayCause] || activity.delayCause;
        });
        const fields = [
            ["Employee Name", data.fields.employeeName],
            ["Department / Team", data.fields.departmentTeam],
            ["Position / Role", data.fields.positionRole],
            ["Immediate Supervisor", data.fields.immediateSupervisor],
            ["Study Date", data.fields.studyDate],
            ["Total Working Hours", data.fields.totalWorkingHours]
        ];
        const details = fields.map(([label, value]) =>
            `<div class="field"><label>${escapeHtml(label)}</label><p class="field-value">${escapeHtml(value || "—")}</p></div>`).join("");
        const activities = data.activities.map(activity => `<tr><td>${escapeHtml(activity.task === "Other task" ? activity.otherTask : activity.task)}</td><td>${escapeHtml(formatTime12Hour(activity.startTime))}</td><td>${escapeHtml(formatTime12Hour(activity.endTime))}</td><td>${escapeHtml(activity.frequency)}</td><td>${escapeHtml(activity.volume)}</td><td>${escapeHtml(decimalHours(activity.durationHours))}</td><td>${escapeHtml(decimalHours(activity.waitingHours))}</td><td>${escapeHtml(activity.delayCause)}${activity.otherDelayCause ? `: ${escapeHtml(activity.otherDelayCause)}` : ""}</td><td>${escapeHtml(decimalHours(activity.activeHours))}</td><td>${escapeHtml(decimalHours(activity.averageActiveHours))}</td><td>${escapeHtml(activity.systemUsed)}</td><td>${escapeHtml(activity.workMode)}</td></tr>`).join("");
        const questions = [...form.querySelectorAll('textarea[name="answers"]')].map((field, index) => {
            const label = field.labels?.[0]?.textContent?.replace("*", "").trim() || `Question ${index + 1}`;
            return `<div class="question-item"><span class="question-number">${index + 1}</span><div class="question-content"><label>${escapeHtml(label)}</label><p class="field-value field-value-multiline">${escapeHtml(field.value || "—").replaceAll("\n", "<br>")}</p></div></div>`;
        }).join("");
        return `<!doctype html><html lang="en" data-theme="light"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Time and Motion Study - Employee Forms</title><link rel="stylesheet" href="/css/site.css"><link rel="stylesheet" href="/css/employee-form.css"><link rel="stylesheet" href="/css/role-theme.css"></head><body><main class="employee-page"><header class="page-header"><div class="header-topline"><div><p class="eyebrow">TIME AND MOTION STUDY</p><h1>Time and Motion Study - Employee Forms</h1><p class="lead">Completed workday activity record.</p></div><div class="employee-header-actions"><div class="m88-page-brand"><img class="m88-logo m88-logo-light" src="/images/m88_logo.png" alt="Madison88"></div></div></div></header><section class="form-card"><div class="section-title"><span>A</span><div><p class="eyebrow">EMPLOYEE DETAILS</p><h2>Employee Information</h2></div></div><div class="field-grid">${details}</div></section><section class="form-card"><div class="section-title"><span>B</span><div><p class="eyebrow">ONE-DAY ACTIVITY LOG</p><h2>Activity Log</h2></div></div><div class="table-scroll"><table class="activity-table"><thead><tr><th>Core Task</th><th>Start Time</th><th>End Time</th><th>Frequency<br><span>(Periodic Tasks)</span></th><th>Volume<br><span>(No. of Transactions)</span></th><th>Duration (Decimal Hours)</th><th>Waiting / Delay (Decimal Hours)</th><th>Delay Cause</th><th>Active Time (Decimal Hours)</th><th>Average Time / Transaction (Decimal Hours)</th><th>System / Tool Used</th><th>Work Mode</th></tr></thead><tbody>${activities}</tbody></table></div></section><section class="form-card"><div class="section-title"><span>C</span><div><p class="eyebrow">END-OF-DAY REFLECTION</p><h2>End-of-Day Questions</h2></div></div><div class="question-list">${questions}</div></section><p class="print-note">Choose “Save as PDF” in the print dialog and turn off “Headers and footers”.</p></main><script>window.addEventListener('load',()=>window.print())</script></body></html>`;
    }

    function openPrintReport(printWindow) {
        const data = collectData();
        const reportFileName = `TMS_${fileToken(data.fields.departmentTeam)}_Employee_${respondentSurname(data.fields.employeeName)}_${savedDateToken()}`;
        const totals = data.activities.reduce((sum, activity) => {
            sum.volume += Number(activity.volume) || 0;
            sum.duration += Number(activity.durationHours) * 60 || 0;
            sum.waiting += Number(activity.waitingHours) * 60 || 0;
            sum.active += Number(activity.activeHours) * 60 || 0;
            return sum;
        }, { volume: 0, duration: 0, waiting: 0, active: 0 });
        const average = totals.volume ? totals.active / totals.volume : 0;
        const totalsRow = `<tr><th colspan="4">Totals / Averages</th><td>${totals.volume}</td><td>${formatTimeTotal(totals.duration)}</td><td>${formatTimeTotal(totals.waiting)}</td><td></td><td>${formatTimeTotal(totals.active)}</td><td>${formatTimeTotal(average)}</td><td colspan="2"></td></tr>`;
        const reportHtml = buildReportHtml()
            .replace("</tbody>", `</tbody><tfoot>${totalsRow}</tfoot>`)
            .replace("window.addEventListener('load',()=>window.print())", "window.addEventListener('load',()=>setTimeout(()=>{window.focus();window.print()},250))")
            .replace("Time and Motion Study - Employee Forms</title>", `${escapeHtml(reportFileName)}</title>`);
        printWindow.document.open();
        printWindow.document.write(reportHtml);
        printWindow.document.close();
    }

    document.getElementById("exportEmployeePdf")?.addEventListener("click", () => {
        if (!taskCatalogLoaded || !validateForm()) return;
        clearTimeout(draftTimer);
        for (const row of allRows()) recalculate(row);
        const printWindow = window.open("", "_blank");
        if (!printWindow) {
            showFormFeedback("Printable form unavailable", "Allow pop-ups for this site to open the printable form.");
            return;
        }
        openPrintReport(printWindow);
    });

    function validateForm() {
        for (const row of allRows()) recalculate(row);
        const invalidFields = [...form.querySelectorAll(":invalid")];
        form.querySelectorAll(".invalid-field").forEach(field => field.classList.remove("invalid-field"));
        invalidFields.forEach(field => field.classList.add("invalid-field"));
        if (invalidFields.length) {
            invalidFields[0].focus({ preventScroll: true });
            showFormFeedback("Form incomplete", "Please complete all required fields and review the highlighted values.");
            return false;
        }
        updateTotals();
        activityMessage.textContent = "";
        return true;
    }

    department.addEventListener("change", () => { updatePositions(); scheduleDraft(); });
    position.addEventListener("change", () => { updateTaskChoices(); scheduleDraft(); });
    document.getElementById("totalWorkingHours").addEventListener("change", () => { updateTotals(); scheduleDraft(); });
    document.getElementById("addActivity").addEventListener("click", () => {
        if (!taskCatalogLoaded) {
            activityMessage.textContent = "Loading the task list. Please wait a moment.";
            return;
        }
        addRow();
        scheduleDraft();
    });
    rows.addEventListener("input", event => {
        const row = event.target.closest(".activity-row");
        if (event.target.matches(".waiting-hours")) delete event.target.dataset.decimalHours;
        if (row) recalculate(row);
        if (event.target.matches("input, select")) event.target.classList.remove("invalid-field");
        scheduleDraft();
    });
    rows.addEventListener("focusout", event => {
        if (!event.target.matches(".waiting-hours")) return;
        convertWaitingToHours(event.target);
        const row = event.target.closest(".activity-row");
        if (row) recalculate(row);
        scheduleDraft();
    });
    rows.addEventListener("change", event => {
        const row = event.target.closest(".activity-row");
        if (!row) return;
        if (event.target.matches(".task-select")) toggleOtherTask(event.target);
        if (event.target.matches(".delay-cause")) toggleOtherDelay(event.target);
        recalculate(row);
        scheduleDraft();
    });
    rows.addEventListener("click", async event => {
        const remove = event.target.closest(".remove-activity");
        if (!remove) return;
        if (allRows().length <= 1) {
            activityMessage.textContent = "At least one activity row is required.";
            return;
        }
        let confirmed;
        try {
            confirmed = await window.confirmAction({
                title: "Remove activity row",
                message: "Are you sure you want to remove this activity row?"
            });
        } catch (error) {
            activityMessage.textContent = error.message;
            return;
        }
        if (!confirmed) return;
        remove.closest("tr").remove();
        allRows().forEach((row, index) => row.querySelectorAll("[name]").forEach(field => {
            field.name = field.name.replace(/activities\[\d+\]/, `activities[${index}]`);
        }));
        updateTotals();
        scheduleDraft();
    });
    form.addEventListener("keydown", event => {
        if (event.key !== "Enter" || !(event.target instanceof HTMLInputElement)
            || event.target.type === "submit" || event.target.type === "button") return;
        event.preventDefault();
        const textboxes = [...form.querySelectorAll("input:not([type='hidden']):not(:disabled):not([readonly])")]
            .filter(field => !field.hidden && field.getClientRects().length > 0);
        const next = textboxes[textboxes.indexOf(event.target) + 1];
        next?.focus({ preventScroll: true });
    });
    form.addEventListener("focusout", event => {
        const field = event.target;
        if (field.matches('textarea[name="answers"]')) {
            const formatted = field.value.replace(/(^\s*|\.\s+)([a-z])/g, (_, prefix, letter) => prefix + letter.toUpperCase());
            if (formatted !== field.value) {
                field.value = formatted;
                scheduleDraft();
            }
            return;
        }
        if (!["employeeFirstName", "employeeLastName", "immediateSupervisor"].includes(field.id)) return;
        const formatted = titleCaseName(field.value);
        if (formatted === field.value) return;
        field.value = formatted;
        scheduleDraft();
    });
    form.addEventListener("input", event => {
        if (event.target.matches("input, select, textarea")) {
            event.target.classList.remove("invalid-field");
            scheduleDraft();
        }
    });
    let isSubmitting = false;
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (isSubmitting) return;
        const submitMode = event.submitter?.value || "submit";
        if (submitMode === "save" && !form.dataset.submissionId) {
            showFormFeedback("Form unavailable", "This form is not linked to a saved record. Return to My Forms and open it again to edit.");
            return;
        }
        if (!taskCatalogLoaded) {
            showFormFeedback("Please wait", "The task list is still loading. Please wait a moment and try again.");
            return;
        }
        if (!validateForm()) return;
        const isEdit = submitMode === "save" || Boolean(form.dataset.submissionId);
        clearTimeout(draftTimer);
        clearTimeout(draftAuditTimer);
        isSubmitting = true;
        try {
            await saveCompletedRecord(!isEdit);
            if (!isEdit) window.MadisonDraftRecovery?.clear(form);
            showFormFeedback(
                isEdit ? "Form updated" : "Form submitted",
                isEdit ? "Your employee form was updated successfully." : "Your employee form was submitted successfully.",
                "success"
            );
            window.setTimeout(() => window.location.assign(form.dataset.listUrl), 3000);
        } catch (error) {
            isSubmitting = false;
            showFormFeedback("Submission incomplete", error.message);
        }
    });
    window.addEventListener("pagehide", () => {
        if (isSubmitting || !form.dataset.draftUrl) return;
        clearTimeout(draftTimer);
        clearTimeout(draftAuditTimer);
        saveLocalDraft();
        void saveDraft();
    });
    const logoutForm = document.getElementById("logoutForm");
    logoutForm.addEventListener("submit", async event => {
        event.preventDefault();
        clearTimeout(draftTimer);
        clearTimeout(draftAuditTimer);
        try {
            saveLocalDraft();
            if (form.dataset.draftUrl) await saveDraft();
        } catch (error) {
            console.error("Could not save the employee draft before logout.", error);
        }
        logoutForm.submit();
    });
    form.querySelectorAll("input, select, textarea").forEach(field => field.addEventListener("input", () => field.classList.remove("invalid-field")));

    taskCatalogRequest.then(() => {
        let savedDraft = null;
        try {
            savedDraft = JSON.parse(document.getElementById("saved-employee-draft").textContent);
        } catch (error) {
            console.warn("The signed-in employee's saved draft could not be read.", error);
        }
        let previousSectionA = null;
        try {
            previousSectionA = JSON.parse(document.getElementById("previous-employee-section-a")?.textContent || "null");
        } catch (error) {
            console.warn("The previous employee Section A data could not be read.", error);
        }
        const localDraft = window.MadisonDraftRecovery?.load(form);
        const draftToRestore = localDraft || savedDraft;
        const restoredDraft = restoreDraft(draftToRestore);
        department.value = form.dataset.defaultDepartment || "";
        if (restoredDraft) {
            updatePositions(draftToRestore?.fields?.positionRole || "");
            draftStatus.textContent = localDraft
                ? "Your latest local draft backup was restored and will be saved to your account."
                : "Your saved employee draft was restored.";
            if (localDraft) void saveDraft();
        } else if (previousSectionA) {
            updatePositions(previousSectionA?.fields?.positionRole || "");
            restoreSectionA(previousSectionA);
            addRow();
            draftStatus.textContent = "Section A was restored from your latest submitted form. Study Date and Total Working Hours are blank for this new form.";
        } else {
            updatePositions();
            addRow();
            draftStatus.textContent = "Draft autosaves to your account as you work.";
        }
        updateTotals();
    });
})();
