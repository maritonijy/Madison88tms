(() => {
    const button = document.getElementById("exportFormsCsv");
    const excelButton = document.getElementById("exportFormsExcel");
    const dataElement = document.getElementById("myFormsData");
    const exportMessage = document.getElementById("exportMessage");
    const table = document.getElementById("formsTable");
    const search = document.getElementById("formsSearch");
    const sort = document.getElementById("formsSort");
    const formType = document.getElementById("formsType");
    const department = document.getElementById("formsDepartment");
    const status = document.getElementById("formsStatus");
    const filterCount = document.getElementById("formsFilterCount");
    const pagination = document.getElementById("formsPagination");
    const paginationSummary = document.getElementById("formsPaginationSummary");
    const paginationControls = document.getElementById("formsPaginationControls");
    const pageSize = 10;
    let currentPage = 1;
    const get = (object, key) => {
        if (!object || typeof object !== "object") return undefined;
        const actualKey = Object.keys(object).find(candidate => candidate.toLowerCase() === key.toLowerCase());
        return actualKey === undefined ? undefined : object[actualKey];
    };
    const text = value => value == null ? "" : typeof value === "object" ? JSON.stringify(value) : String(value);

    if (table && search && sort) {
        const body = table.tBodies[0];
        const rows = [...body.rows];
        const createPageButton = (label, page, options = {}) => {
            const button = document.createElement("button");
            button.type = "button";
            button.className = `records-pagination-button${options.current ? " is-current" : ""}`;
            button.textContent = label;
            if (options.label) button.setAttribute("aria-label", options.label);
            if (options.current) button.setAttribute("aria-current", "page");
            if (options.disabled) button.disabled = true;
            button.addEventListener("click", () => {
                currentPage = page;
                renderPagination(rows.filter(row => row.dataset.filtered !== "true"));
            });
            return button;
        };
        const renderPagination = visibleRows => {
            if (!pagination || !paginationSummary || !paginationControls) return;
            const total = visibleRows.length;
            const pageCount = Math.max(1, Math.ceil(total / pageSize));
            currentPage = Math.min(Math.max(currentPage, 1), pageCount);
            const first = total === 0 ? 0 : (currentPage - 1) * pageSize + 1;
            const last = Math.min(currentPage * pageSize, total);
            paginationSummary.textContent = total === 0
                ? "Showing 0 of 0 records"
                : `Showing ${first}–${last} of ${total} records`;
            paginationControls.replaceChildren();

            const previous = createPageButton("Previous", Math.max(1, currentPage - 1), {
                label: "Go to previous page",
                disabled: currentPage === 1
            });
            previous.classList.add("records-pagination-previous");
            paginationControls.append(previous);

            const pages = [];
            if (pageCount <= 7) {
                for (let page = 1; page <= pageCount; page++) pages.push(page);
            } else if (currentPage <= 4) {
                pages.push(1, 2, 3, 4, "ellipsis", pageCount);
            } else if (currentPage >= pageCount - 3) {
                pages.push(1, "ellipsis", pageCount - 3, pageCount - 2, pageCount - 1, pageCount);
            } else {
                pages.push(1, "ellipsis", currentPage - 1, currentPage, currentPage + 1, "ellipsis", pageCount);
            }

            for (const page of pages) {
                if (page === "ellipsis") {
                    const ellipsis = document.createElement("span");
                    ellipsis.className = "records-pagination-ellipsis";
                    ellipsis.textContent = "…";
                    paginationControls.append(ellipsis);
                    continue;
                }
                paginationControls.append(createPageButton(String(page), page, {
                    current: page === currentPage,
                    label: `Go to page ${page}`
                }));
            }

            const next = createPageButton("Next", Math.min(pageCount, currentPage + 1), {
                label: "Go to next page",
                disabled: currentPage === pageCount
            });
            next.classList.add("records-pagination-next");
            paginationControls.append(next);

            const firstVisibleIndex = (currentPage - 1) * pageSize;
            const lastVisibleIndex = firstVisibleIndex + pageSize;
            visibleRows.forEach((row, index) => {
                row.hidden = index < firstVisibleIndex || index >= lastVisibleIndex;
            });
        };
        const filterAndSort = (resetPage = false) => {
            if (resetPage) currentPage = 1;
            const query = search.value.trim();
            rows.sort((left, right) => {
                const difference = new Date(left.dataset.savedDate).getTime() - new Date(right.dataset.savedDate).getTime();
                return sort.value === "asc" ? difference : -difference;
            });
            const visibleRows = [];
            for (const row of rows) {
                const matchesType = !formType
                    || formType.value === "All"
                    || row.dataset.formType === formType.value;
                const matchesDepartment = !department
                    || department.value === "All"
                    || row.dataset.department === department.value;
                const matchesStatus = !status
                    || status.value === "All"
                    || row.dataset.formStatus === status.value;
                const matchesSearch = search.type === "date"
                    ? !query || row.dataset.studyDate === query
                    : row.textContent.toLocaleLowerCase().includes(query.toLocaleLowerCase());
                const matches = matchesType && matchesDepartment && matchesStatus && matchesSearch;
                row.dataset.filtered = matches ? "false" : "true";
                row.hidden = !matches;
                body.append(row);
                if (matches) visibleRows.push(row);
            }
            if (filterCount) {
                filterCount.innerHTML = `Showing <strong>${visibleRows.length}</strong> of <strong>${rows.length}</strong> records`;
            }
            renderPagination(visibleRows);
        };
        search.addEventListener("input", () => filterAndSort(true));
        sort.addEventListener("change", () => filterAndSort(true));
        formType?.addEventListener("change", () => filterAndSort(true));
        department?.addEventListener("change", () => filterAndSort(true));
        status?.addEventListener("change", () => filterAndSort(true));
        filterAndSort(true);
    }

    const exportButton = button || excelButton;
    if (!exportButton || !dataElement) return;

    const csvCell = value => {
        const cell = String(value ?? "").replace(/^[\t\r ]*[=+\-@]/, match => `'${match}`);
        return `"${cell.replaceAll('"', '""')}"`;
    };
    const wrapText = value => {
        const words = String(value ?? "").split(/\s+/);
        const lines = [];
        let line = "";
        for (const word of words) {
            if (line && `${line} ${word}`.length > 60) {
                lines.push(line);
                line = word;
            } else {
                line = line ? `${line} ${word}` : word;
            }
        }
        if (line) lines.push(line);
        return lines.join("\n");
    };
    const parseFormData = record => {
        try {
            const value = get(record, "FormDataJson");
            return typeof value === "string" ? JSON.parse(value) : value || {};
        } catch (error) {
            console.error("Could not read a saved form response for CSV export.", error);
            return {};
        }
    };
    const dateOnly = value => {
        const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(String(value || ""));
        return match ? `${match[1]}/${match[2]}/${match[3]}` : "";
    };
    const savedDateTime = value => {
        const date = new Date(value);
        if (Number.isNaN(date.getTime())) return "";
        const pad = number => String(number).padStart(2, "0");
        return `${date.getFullYear()}/${pad(date.getMonth() + 1)}/${pad(date.getDate())} - ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
    };
    const timeWithMeridiem = value => {
        const match = /^(\d{1,2}):(\d{2})(?::\d{2})?\s*(AM|PM)?$/i.exec(String(value || "").trim());
        if (!match) return String(value || "");
        let hour = Number(match[1]);
        const suffix = match[3]?.toUpperCase();
        if (suffix) {
            hour = hour % 12 + (suffix === "PM" ? 12 : 0);
        }
        return `${hour % 12 || 12}:${match[2]} ${hour >= 12 ? "PM" : "AM"}`;
    };
    const decimalHours = value => {
        if (value == null || value === "") return "";
        const hours = Number(value);
        return Number.isFinite(hours) ? hours.toFixed(2) : "";
    };
    const decimalHoursFromMinutes = value => {
        if (value == null || value === "") return "";
        const hours = Number(value) / 60;
        return Number.isFinite(hours) ? hours.toFixed(2) : "";
    };
    const delayCause = value => ({
        A: "Approval",
        B: "Missing / awaiting information",
        C: "System issue or response",
        D: "External party (customer / vendor)",
        E: "Other (specify)",
        N: "None"
    })[String(value || "").toUpperCase()] || String(value || "");
    const questionHeaders = questions => questions.map((question, index) => `C - ${index + 1}. ${question}`);
    const employeeQuestions = [
        "Which activity took the most time today? State the activity and approximate time.",
        "Is there any additional job or task that is not included above? If so, describe it.",
        "What, if anything, caused a delay or waiting time today?",
        "Which activity required rework or correction today? What caused the rework, if known?",
        "Which activities are performed repeatedly or follow the same steps most days?",
        "Which activity required work outside the main system or involved duplicate encoding? Describe briefly.",
        "What change could make the process clearer, faster, or less repetitive?"
    ];
    const managerQuestions = [
        "Does the activity log reasonably reflect the work performed for the role? If not, identify the specific difference and the reason.",
        "Are there recurring tasks or activities not captured in the employee log? If yes, list them.",
        "Which tasks commonly experience backlog, overtime, waiting, or rework? State the task and the observable reason, if known.",
        "Is current capacity generally sufficient for the observed workload? Explain using volume, time, backlog, seasonality, or other observable factors.",
        "Which process characteristics may support simplification, standardization, system improvement, or automation? (Do not assume automation is appropriate.)",
        "What constraints should be considered before changing the process? (e.g., approvals, controls, compliance, customer requirements, data quality, system limitations.)"
    ];
    const employeeActivityHeaders = [
        "B - Core Task",
        "B - Start-End Time",
        "B - Frequency (Periodic Tasks)",
        "B - Volume (No. of Transactions)",
        "B - Duration (Decimal Hours)",
        "B - Waiting/Delay (Decimal Hours)",
        "B - Delay Cause",
        "B - Active Time (Decimal Hours)",
        "B - Average Time/Transaction (Decimal Hours)",
        "B - System/Tools Used",
        "B - Work Mode"
    ];
    const managerActivityHeaders = [
        "B - Task / Process",
        "B - Task Percentage",
        "B - Frequency",
        "B - Volume (No. per Day)",
        "B - Average Decimal Hours / Instance",
        "B - Start-End Time",
        "B - Percentage of Team Performing",
        "B - Consistent with Employee Log",
        "B - Difference / Remarks",
        "B - Main Waiting Cause",
        "B - Rework Percentage",
        "B - Work Mode",
        "B - Basis"
    ];
    const employeeActivityValues = activity => {
        const task = get(activity, "task");
        const otherTask = get(activity, "otherTask");
        const cause = delayCause(get(activity, "delayCause"));
        const otherCause = get(activity, "otherDelayCause");
        return [
            task === "Other task" ? otherTask : task,
            `${timeWithMeridiem(get(activity, "startTime"))} - ${timeWithMeridiem(get(activity, "endTime"))}`,
            get(activity, "frequency"),
            get(activity, "volume"),
            decimalHours(get(activity, "durationHours")),
            decimalHours(get(activity, "waitingHours")),
            otherCause ? `${cause}: ${otherCause}` : cause,
            decimalHours(get(activity, "activeHours")),
            decimalHours(get(activity, "averageActiveHours")),
            get(activity, "systemUsed"),
            get(activity, "workMode")
        ];
    };
    const managerActivityValues = activity => {
        const cause = get(activity, "WaitingCause");
        const otherCause = get(activity, "OtherCause");
        return [
            get(activity, "Task"),
            get(activity, "TaskPercentage"),
            get(activity, "Frequency"),
            get(activity, "VolumePerDay"),
            decimalHours(get(activity, "AverageHours")) || decimalHoursFromMinutes(get(activity, "AverageMinutes")),
            `${timeWithMeridiem(get(activity, "StartTime"))} - ${timeWithMeridiem(get(activity, "EndTime"))}`,
            get(activity, "TeamPercentage"),
            get(activity, "LogMatch"),
            get(activity, "Difference"),
            otherCause ? `${cause}: ${otherCause}` : cause,
            get(activity, "ReworkPercentage"),
            get(activity, "WorkMode"),
            get(activity, "Basis")
        ];
    };
    const answersFor = (formData, isEmployee) => {
        const answers = get(formData, isEmployee ? "answers" : "Answers") || [];
        return answers.map(answer => text(typeof answer === "string" ? answer : get(answer, "Response")));
    };
    const rowFor = (record, formData, isEmployee, activityCount, questionCount, email) => {
        const fields = get(formData, "fields") || {};
        const activities = get(formData, isEmployee ? "activities" : "Rows") || [];
        const answers = answersFor(formData, isEmployee);
        const row = [
            savedDateTime(get(record, "CreatedAt")),
            email,
            isEmployee
                ? get(fields, "employeeName") || get(record, "Title")
                : get(formData, "SupervisorName") || get(record, "Title"),
            isEmployee
                ? get(fields, "departmentTeam") || get(record, "Department")
                : get(formData, "Department") || get(record, "Department"),
            isEmployee
                ? get(fields, "positionRole") || get(record, "Position")
                : get(formData, "Position") || get(record, "Position")
        ];
        if (isEmployee) {
            row.push(
                get(fields, "immediateSupervisor"),
                dateOnly(get(fields, "studyDate") || get(record, "StudyDate")),
                get(fields, "totalWorkingHours")
            );
        } else {
            row.push(
                get(formData, "Headcount"),
                get(formData, "EmployeeCount"),
                dateOnly(get(formData, "StudyDate") || get(record, "StudyDate"))
            );
        }

        const activityValues = isEmployee ? employeeActivityValues : managerActivityValues;
        const activityHeaders = isEmployee ? employeeActivityHeaders : managerActivityHeaders;
        for (let index = 0; index < activityCount; index++) {
            const values = activities[index] ? activityValues(activities[index]) : [];
            for (let column = 0; column < activityHeaders.length; column++) {
                row.push(values[column] ?? "");
            }
        }
        for (let index = 0; index < questionCount; index++) row.push(wrapText(answers[index] || ""));
        return row;
    };

    const exportForms = async event => {
        let records;
        try {
            records = JSON.parse(dataElement.textContent);
        } catch (error) {
            console.error("Could not read the saved forms for CSV export.", error);
            return;
        }
        if (!Array.isArray(records) || records.length === 0) return;

        const isEmployee = exportButton.dataset.formKind === "Employee";
        const questions = isEmployee ? employeeQuestions : managerQuestions;
        const activityHeaders = isEmployee ? employeeActivityHeaders : managerActivityHeaders;
        const responseType = isEmployee ? "activities" : "Rows";
        const responses = records.map(record => {
            const formData = parseFormData(record);
            return { record, formData, activities: get(formData, responseType) || [] };
        }).sort((left, right) =>
            new Date(get(right.record, "CreatedAt")).getTime() - new Date(get(left.record, "CreatedAt")).getTime());
        const activityCount = Math.max(1, ...responses.map(response => response.activities.length));
        const headers = [
            "Date and Time the Form Was Saved/Completed",
            "Email Account/Registered Account",
            isEmployee ? "A - Employee Name" : "A - Manager/Supervisor Name",
            "A - Department/Team",
            "A - Position/Role",
            ...(isEmployee
                ? ["A - Immediate Supervisor", "A - Study Date", "A - Total Working Hours"]
                : ["A - Team Headcount (FTE)", "A - Employees Included", "A - Study Date"]),
            ...Array.from({ length: activityCount }, (_, index) =>
                activityHeaders.map(header => index === 0 ? header : `${header} (Activity ${index + 1})`)).flat(),
            ...questionHeaders(questions)
        ];
        const email = exportButton.dataset.accountEmail || "";
        const rows = [
            headers,
            ...responses.map(response => rowFor(response.record, response.formData, isEmployee, activityCount, questions.length, email))
        ];
        const date = new Date();
        const pad = number => String(number).padStart(2, "0");
        const dateToken = `${date.getFullYear()}${pad(date.getMonth() + 1)}${pad(date.getDate())}`;
        const fileToken = value => String(value || "").trim().replace(/[^a-z0-9]+/gi, "_").replace(/^_+|_+$/g, "") || "Unknown";
        const firstRecord = responses[0].record;
        const department = get(firstRecord, "Department") || "Unknown";
        const title = get(firstRecord, "Title") || "Unknown";
        const surname = title.trim().split(/\s+/).at(-1) || "Unknown";
        const fileBase = `TMS_${fileToken(department)}_${fileToken(exportButton.dataset.recordType)}_${fileToken(surname)}_${dateToken}`;

        if (event.currentTarget === excelButton) {
            const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || "";
            excelButton.disabled = true;
            if (exportMessage) exportMessage.textContent = "Preparing the wrapped Excel file…";
            try {
                const response = await fetch(excelButton.dataset.exportUrl, {
                    method: "POST",
                    headers: {
                        "Content-Type": "application/json",
                        "RequestVerificationToken": token
                    },
                    body: JSON.stringify({ rows: rows.map(row => row.map(text)) })
                });
                if (!response.ok) {
                    const result = await response.json().catch(() => ({}));
                    throw new Error(result.message || `Excel export failed (${response.status}).`);
                }
                if (!response.headers.get("Content-Type")?.startsWith("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")) {
                    throw new Error("The Excel export response was not a workbook. Please sign in again and retry.");
                }
                const blob = await response.blob();
                const link = document.createElement("a");
                link.href = URL.createObjectURL(blob);
                link.download = `${fileBase}.xlsx`;
                document.body.append(link);
                link.click();
                link.remove();
                setTimeout(() => URL.revokeObjectURL(link.href), 0);
                if (exportMessage) exportMessage.textContent = "Excel file downloaded.";
            } catch (error) {
                if (exportMessage) exportMessage.textContent = error.message || "The Excel file could not be created.";
                console.error("Could not export the saved forms to Excel.", error);
            } finally {
                excelButton.disabled = false;
            }
            return;
        }

        const fileName = `${fileBase}.csv`;
        const csv = "\uFEFF" + rows.map((row, index) =>
            row.map(value => csvCell(index === 0 ? value : wrapText(value))).join(",")).join("\r\n");
        const blob = new Blob([csv], { type: "text/csv;charset=utf-8" });
        if (window.showSaveFilePicker) {
            try {
                const fileHandle = await window.showSaveFilePicker({
                    suggestedName: fileName,
                    types: [{ description: "CSV file", accept: { "text/csv": [".csv"] } }]
                });
                const writable = await fileHandle.createWritable();
                await writable.write(blob);
                await writable.close();
                return;
            } catch (error) {
                if (error?.name === "AbortError") return;
                console.error("Could not save the CSV to the selected location.", error);
            }
        }

        const link = document.createElement("a");
        link.href = URL.createObjectURL(blob);
        link.download = fileName;
        document.body.append(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 0);
    };

    button?.addEventListener("click", exportForms);
    excelButton?.addEventListener("click", exportForms);
})();
