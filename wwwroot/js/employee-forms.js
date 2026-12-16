(() => {
    const dataElement = document.getElementById("employeeFormsData");
    const table = document.getElementById("employeeFormsTable");
    const search = document.getElementById("employeeFormsSearch");
    const monthFilter = document.getElementById("employeeFormsMonth");
    const sortColumn = document.getElementById("employeeFormsSortColumn");
    const sortDirection = document.getElementById("employeeFormsSortDirection");
    const exportButton = document.getElementById("exportDepartmentCsv");
    const sheetDescription = document.getElementById("employeeSheetDescription");
    const searchEmpty = document.getElementById("employeeSearchEmpty");
    const responsePanel = document.getElementById("employeeResponsesPanel");
    const sheetTabs = [...document.querySelectorAll(".employee-workbook-tab")];
    if (!dataElement || !table || !search || !monthFilter || !sortColumn || !sortDirection) return;

    const get = (object, key) => {
        if (!object || typeof object !== "object") return undefined;
        const actualKey = Object.keys(object).find(candidate => candidate.toLowerCase() === key.toLowerCase());
        return actualKey === undefined ? undefined : object[actualKey];
    };
    const text = value => value == null ? "" : typeof value === "object" ? JSON.stringify(value) : String(value);
    const decimalHours = value => {
        const hours = Number(value);
        return Number.isFinite(hours) ? hours.toFixed(2) : "";
    };
    const timeWithMeridiem = value => {
        const match = /^(\d{1,2}):(\d{2})(?::\d{2})?\s*(AM|PM)?$/i.exec(String(value || "").trim());
        if (!match) return text(value);
        let hour = Number(match[1]);
        if (match[3]) hour = hour % 12 + (match[3].toUpperCase() === "PM" ? 12 : 0);
        return `${hour % 12 || 12}:${match[2]} ${hour >= 12 ? "PM" : "AM"}`;
    };
    const dateOnly = value => {
        const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(value || ""));
        return match ? `${match[1]}/${match[2]}/${match[3]}` : text(value);
    };
    const dateTime = value => {
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return "";
        const pad = number => String(number).padStart(2, "0");
        return `${date.getFullYear()}/${pad(date.getMonth() + 1)}/${pad(date.getDate())} - ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
    };
    const delayCause = value => ({
        A: "Approval",
        B: "Missing / awaiting information",
        C: "System issue or response",
        D: "External party (customer / vendor)",
        E: "Other (specify)",
        N: "None"
    })[String(value || "").toUpperCase()] || text(value);
    const questionElement = document.getElementById("employeeQuestionLabels");
    let questions = [];
    try {
        questions = questionElement ? JSON.parse(questionElement.textContent) : [];
    } catch (error) {
        console.error("Could not read employee response question labels.", error);
        return;
    }
    const activitiesColumns = [
        ["Core Task", activity => get(activity, "task") === "Other task" ? get(activity, "otherTask") : get(activity, "task")],
        ["Start-End Time", activity => `${timeWithMeridiem(get(activity, "startTime"))} - ${timeWithMeridiem(get(activity, "endTime"))}`],
        ["Frequency (Periodic Tasks)", activity => get(activity, "frequency")],
        ["Volume (No. of Transactions)", activity => get(activity, "volume")],
        ["Duration (Decimal Hours)", activity => decimalHours(get(activity, "durationHours"))],
        ["Waiting/Delay (Decimal Hours)", activity => decimalHours(get(activity, "waitingHours"))],
        ["Delay Cause", activity => {
            const cause = delayCause(get(activity, "delayCause"));
            const other = get(activity, "otherDelayCause");
            return other ? `${cause}: ${other}` : cause;
        }],
        ["Active Time (Decimal Hours)", activity => decimalHours(get(activity, "activeHours"))],
        ["Average Time/Transaction (Decimal Hours)", activity => decimalHours(get(activity, "averageActiveHours"))],
        ["System/Tools Used", activity => get(activity, "systemUsed")],
        ["Work Mode", activity => get(activity, "workMode")]
    ];
    const headers = [
        "Date and Time the Form Was Saved/Completed",
        "Form",
        "Email Account/Registered Account",
        "A - Employee Name",
        "A - Department/Team",
        "A - Position/Role",
        "Response Status",
        "A - Immediate Supervisor",
        "A - Study Date",
        "A - Total Working Hours"
    ];

    let records;
    try {
        records = JSON.parse(dataElement.textContent);
    } catch (error) {
        console.error("Could not read department employee forms.", error);
        return;
    }
    if (!Array.isArray(records)) return;
    const rows = records.map(record => {
        let formData = {};
        try {
            formData = JSON.parse(get(record, "FormDataJson") || "{}");
        } catch (error) {
            console.error("Could not read an employee form response.", error);
        }
        return { record, formData, activities: get(formData, "activities") || [], answers: get(formData, "answers") || [] };
    });
    const answerCount = Math.max(questions.length, ...rows.map(row => row.answers.length));
    const allHeaders = [
        "Action",
        ...headers,
        ...activitiesColumns.map(([label]) => `B - ${label}`),
        ...Array.from({ length: answerCount }, (_, index) =>
            `C - ${index + 1}. ${questions[index] || `Answer ${index + 1}`}`)
    ];
    const head = table.tHead;
    const headerRow = head.insertRow();
    for (const label of allHeaders) {
        const cell = document.createElement("th");
        cell.scope = "col";
        cell.textContent = label;
        headerRow.append(cell);
    }
    const valueRows = rows.flatMap(({ record, formData, activities, answers }) => {
        const fields = get(formData, "fields") || {};
        const studyDate = get(fields, "studyDate") || get(record, "StudyDate");
        const submissionData = [
            dateTime(get(record, "CreatedAt")),
            "Time and Motion Study - Employee Forms",
            get(record, "Email"),
            get(fields, "employeeName") || get(record, "EmployeeName"),
            get(fields, "departmentTeam") || get(record, "Department"),
            get(fields, "positionRole") || get(record, "Position"),
            "Submitted",
            get(fields, "immediateSupervisor"),
            dateOnly(studyDate),
            get(fields, "totalWorkingHours")
        ].map(text);
        const submissionActivities = activities.length ? activities : [null];
        return submissionActivities.map((activity, taskIndex) => {
            const taskValues = activitiesColumns.map(([, value]) => activity ? text(value(activity)) : "");
            const answerValues = Array.from({ length: answerCount }, (_, index) => text(answers[index]));
            return {
                record,
                values: [...submissionData, ...taskValues, ...answerValues],
                timestamp: new Date(get(record, "CreatedAt")).getTime(),
                email: text(get(record, "Email")),
                employeeName: text(get(fields, "employeeName") || get(record, "EmployeeName")),
                position: text(get(fields, "positionRole") || get(record, "Position")),
                studyMonth: String(studyDate || "").slice(0, 7),
                taskIndex
            };
        });
    });
    const body = table.tBodies[0];
    let activeUserId = "";
    const render = () => {
        const query = search.value.trim().toLocaleLowerCase();
        const sortKey = sortColumn.value || "date";
        const direction = sortDirection.value === "asc" ? 1 : -1;
        const filtered = valueRows.filter(row =>
            (!activeUserId || String(get(row.record, "UserId")) === activeUserId)
            && (!monthFilter.value || row.studyMonth === monthFilter.value)
            && row.values.join(" ").toLocaleLowerCase().includes(query));
        filtered.sort((left, right) => {
            if (sortKey === "date") return (left.timestamp - right.timestamp) * direction || left.taskIndex - right.taskIndex;
            const leftText = left[sortKey] || "";
            const rightText = right[sortKey] || "";
            const leftNumber = Number(leftText);
            const rightNumber = Number(rightText);
            if (leftText && rightText && Number.isFinite(leftNumber) && Number.isFinite(rightNumber))
                return (leftNumber - rightNumber) * direction;
            return leftText.localeCompare(rightText, undefined, { sensitivity: "base", numeric: true }) * direction;
        });
        body.replaceChildren();
        for (const row of filtered) {
            const tr = body.insertRow();
            tr.dataset.timestamp = String(row.timestamp);

            const actionCell = tr.insertCell();
            if (row.taskIndex === 0) {
                const actions = document.createElement("div");
                actions.className = "record-row-actions";

                const viewLink = document.createElement("a");
                viewLink.href = `/formdetails/${encodeURIComponent(get(row.record, "Id"))}`;
                viewLink.textContent = "View";
                viewLink.setAttribute("aria-label", `View ${row.employeeName} employee submission`);
                actions.append(viewLink);

                const validationUrl = table.dataset.validationUrl;
                if (validationUrl) {
                    const separator = document.createElement("span");
                    separator.setAttribute("aria-hidden", "true");
                    separator.textContent = "·";
                    actions.append(separator);

                    const validateLink = document.createElement("a");
                    const querySeparator = validationUrl.includes("?") ? "&" : "?";
                    validateLink.href = `${validationUrl}${querySeparator}employeeSubmissionId=${encodeURIComponent(get(row.record, "Id"))}&newForm=true`;
                    validateLink.textContent = "Validate";
                    validateLink.setAttribute("aria-label", `Validate ${row.employeeName} employee submission`);
                    actions.append(validateLink);
                }
                actionCell.append(actions);
            }

            for (const value of row.values) {
                const cell = tr.insertCell();
                cell.textContent = value;
            }
        }
        if (searchEmpty) searchEmpty.hidden = filtered.length > 0;
        return filtered;
    };
    search.addEventListener("input", render);
    monthFilter.addEventListener("change", render);
    sortColumn.addEventListener("change", render);
    sortDirection.addEventListener("change", render);
    sheetTabs.forEach(tab => tab.addEventListener("click", () => {
        activeUserId = tab.dataset.sheetUserId || "";
        sheetTabs.forEach(item => {
            const selected = item === tab;
            item.classList.toggle("is-active", selected);
            item.setAttribute("aria-selected", String(selected));
            item.tabIndex = selected ? 0 : -1;
        });
        if (responsePanel) responsePanel.setAttribute("aria-labelledby", tab.id);
        if (sheetDescription) {
            sheetDescription.textContent = activeUserId
                ? `Showing responses for ${tab.title}.`
                : `Showing all responses for ${sheetDescription.dataset.department}.`;
        }
        render();
    }));
    sheetTabs.forEach((tab, index) => tab.addEventListener("keydown", event => {
        let nextIndex = index;
        if (event.key === "ArrowRight") nextIndex = (index + 1) % sheetTabs.length;
        else if (event.key === "ArrowLeft") nextIndex = (index - 1 + sheetTabs.length) % sheetTabs.length;
        else if (event.key === "Home") nextIndex = 0;
        else if (event.key === "End") nextIndex = sheetTabs.length - 1;
        else return;
        event.preventDefault();
                sheetTabs[nextIndex].focus({ preventScroll: true });
        sheetTabs[nextIndex].click();
    }));
    render();

    exportButton?.addEventListener("click", () => {
        const exportedRows = render();
        const csvCell = value => {
            let result = String(value ?? "");
            if (/^[\t\r ]*[=+\-@]/.test(result)) result = `'${result}`;
            return `"${result.replaceAll('"', '""')}"`;
        };
        const csvRows = [allHeaders.slice(1), ...exportedRows.map(row => row.values)];
        const csv = "\uFEFF" + csvRows.map(row => row.map(csvCell).join(",")).join("\r\n");
        const blob = new Blob([csv], { type: "text/csv;charset=utf-8" });
        const anchor = document.createElement("a");
        const date = new Date();
        anchor.href = URL.createObjectURL(blob);
        anchor.download = `EmployeeForms_${date.getFullYear()}${String(date.getMonth() + 1).padStart(2, "0")}${String(date.getDate()).padStart(2, "0")}.csv`;
        document.body.append(anchor);
        anchor.click();
        anchor.remove();
        setTimeout(() => URL.revokeObjectURL(anchor.href), 0);
    });
})();
