(() => {
    "use strict";

    function installDailyPeriodNavigation() {
        if (window.__adminDailyPeriodNavigationInstalled) return;
        window.__adminDailyPeriodNavigationInstalled = true;

        async function refreshDailySection(url, pushHistory) {
            const currentSection = document.querySelector(".admin-daily-dashboard");
            if (!currentSection || currentSection.getAttribute("aria-busy") === "true") return;

            const scrollState = window.M88ScrollState?.capture();
            currentSection.setAttribute("aria-busy", "true");
            try {
                const response = await fetch(url, {
                    credentials: "same-origin",
                    headers: {
                        "Accept": "text/html",
                        "X-Requested-With": "XMLHttpRequest"
                    }
                });
                if (!response.ok) throw new Error(`Dashboard navigation failed (${response.status}).`);

                const html = await response.text();
                const documentFragment = new DOMParser().parseFromString(html, "text/html");
                const nextSection = documentFragment.querySelector(".admin-daily-dashboard");
                if (!nextSection) throw new Error("The refreshed dashboard section was not found.");

                // Keep the existing section mounted so layout and page scroll do
                // not reset while the selected period changes.
                currentSection.innerHTML = nextSection.innerHTML;
                if (pushHistory) window.history.pushState({ dailyPeriod: true }, "", url);
                window.M88ScrollState?.begin(scrollState);
                window.requestAnimationFrame(() => window.M88ScrollState?.restore(scrollState));
            } catch (error) {
                console.error("The dashboard period could not be updated without a refresh.", error);
                const notice = document.createElement("p");
                notice.className = "admin-notice admin-notice-error";
                notice.setAttribute("role", "alert");
                notice.textContent = "This dashboard period could not be updated. Please try again.";
                currentSection.prepend(notice);
                window.M88ScrollState?.restore(scrollState);
            } finally {
                currentSection.removeAttribute("aria-busy");
                window.M88ScrollState?.finish();
            }
        }

        document.addEventListener("click", async event => {
            const target = event.target;
            const link = target instanceof Element
                ? target.closest(".admin-daily-dashboard .admin-chart-nav-button[href]")
                : null;
            if (!link || event.defaultPrevented || event.button > 0
                || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
                return;
            }

            const currentSection = document.querySelector(".admin-daily-dashboard");
            if (!currentSection) return;
            if (currentSection.getAttribute("aria-busy") === "true") {
                event.preventDefault();
                return;
            }

            event.preventDefault();
            void refreshDailySection(link.href, true);
        }, true);

        window.addEventListener("popstate", () => void refreshDailySection(window.location.href, false));
    }

    installDailyPeriodNavigation();

    const holder = document.getElementById("adminDashboardCharts");
    if (!holder || typeof Chart === "undefined") {
        if (document.querySelector("[data-admin-tooltip]")) {
            installAdminTooltips();
        }
        return;
    }

    let data;
    try {
        data = JSON.parse(holder.textContent || "{}");
    } catch (error) {
        console.error("The dashboard chart data could not be read.", error);
        return;
    }

    const color = (name, fallback) => {
        const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
        return value || fallback;
    };
    let ink = color("--chart-text", color("--ink", "#17303f"));
    let line = color("--chart-grid", color("--line", "#d7e2e9"));
    let blue = color("--chart-primary", color("--blue", "#3f7f9e"));
    let accent = color("--chart-primary-hover", "#f0b429");
    let chartSurface = color("--role-surface", "#ffffff");
    let chartPalette = [1, 2, 3, 4, 5, 6].map(index => color(`--chart-palette-${index}`, blue));
    const chartInstances = () => Object.values(Chart.instances || {});
    const donutRenderers = new Map();
    const dashboardDetailsDialog = document.getElementById("dashboardDetailsDialog");
    const dashboardDetailsTitle = document.getElementById("dashboardDetailsTitle");
    const dashboardDetailsSummary = document.getElementById("dashboardDetailsSummary");
    const dashboardDetailsList = document.getElementById("dashboardDetailsList");
    const detailValue = (entry, key) => {
        if (!entry || typeof entry !== "object") return undefined;
        const actualKey = Object.keys(entry).find(candidate => candidate.toLowerCase() === key.toLowerCase());
        return actualKey === undefined ? undefined : entry[actualKey];
    };

    function navigateDashboard(filters) {
        const url = new URL(window.location.href);
        for (const [key, value] of Object.entries(filters)) {
            if (value === null || value === undefined || value === "") url.searchParams.delete(key);
            else url.searchParams.set(key, value);
        }
        window.location.assign(url.toString());
    }

    function filterByDepartment(department) {
        navigateDashboard({ department });
    }

    function filterByRole(label) {
        if (data.mode !== "general") {
            filterByDepartment(label);
            return;
        }
        const dashboardByRole = {
            Employees: "employee",
            Supervisors: "supervisor",
            Managers: "manager"
        };
        const dashboard = dashboardByRole[label];
        if (dashboard) navigateDashboard({ dashboard, department: null });
    }

    function openDashboardDetails(kind, label) {
        if (!dashboardDetailsDialog || !dashboardDetailsList) return;
        const source = kind === "role" ? data.roleDetails : data.departmentDetails;
        const entries = Array.isArray(source?.[label]) ? source[label] : [];
        const isRole = kind === "role";
        dashboardDetailsTitle.textContent = `${label} details`;
        dashboardDetailsSummary.textContent = isRole
            ? `${entries.length} registered account(s) in this category.`
            : `${entries.length} matching form submission(s) for this department.`;
        dashboardDetailsList.replaceChildren();

        if (entries.length === 0) {
            const empty = document.createElement("p");
            empty.className = "records-empty";
            empty.textContent = isRole
                ? "No registered accounts match this category."
                : "No form submissions match this department.";
            dashboardDetailsList.appendChild(empty);
        } else {
            entries.forEach(entry => {
                const item = document.createElement("article");
                item.className = "admin-dashboard-detail-item";
                const activityDate = isRole
                    ? detailValue(entry, "registeredAt")
                    : detailValue(entry, "submittedAt") || detailValue(entry, "occurredAt");
                const dateColumn = document.createElement("div");
                dateColumn.className = "admin-dashboard-detail-date";
                const dateLabel = document.createElement("span");
                dateLabel.textContent = isRole ? "Created" : "Submitted";
                dateColumn.appendChild(dateLabel);
                if (activityDate) {
                    const date = document.createElement("time");
                    date.dateTime = activityDate;
                    date.textContent = new Date(activityDate).toLocaleString();
                    dateColumn.appendChild(date);
                }
                item.appendChild(dateColumn);

                const content = document.createElement("div");
                content.className = "admin-dashboard-detail-content";
                const name = document.createElement("strong");
                const email = detailValue(entry, "email") || "";
                name.textContent = detailValue(entry, "name") || email || "Account";
                content.appendChild(name);
                if (email) {
                    const emailElement = document.createElement("span");
                    emailElement.textContent = email;
                    content.appendChild(emailElement);
                }
                const meta = document.createElement("span");
                const details = [
                    detailValue(entry, "role"),
                    detailValue(entry, "position"),
                    detailValue(entry, "department")
                ].filter(Boolean);
                meta.textContent = details.join(" · ");
                content.appendChild(meta);
                item.appendChild(content);
                dashboardDetailsList.appendChild(item);
            });
        }

        dashboardDetailsDialog.showModal();
    }

    dashboardDetailsDialog?.querySelector("[data-dashboard-details-close]")
        ?.addEventListener("click", () => dashboardDetailsDialog.close());
    dashboardDetailsDialog?.addEventListener("click", event => {
        if (event.target === dashboardDetailsDialog) dashboardDetailsDialog.close();
    });

    Chart.defaults.color = ink;
    Chart.defaults.font.family = "'Segoe UI', Arial, sans-serif";
    Chart.defaults.font.size = 12;
    Chart.defaults.plugins.legend.display = false;

    const common = {
        responsive: true,
        maintainAspectRatio: false,
        animation: { duration: 400 },
        interaction: { mode: "nearest", intersect: true },
        plugins: {
            tooltip: {
                enabled: true,
                displayColors: false,
                backgroundColor: "#1d3442",
                titleColor: "#ffffff",
                bodyColor: "#ffffff",
                padding: 10,
                callbacks: {
                    title: items => items[0]?.label ?? "",
                    label: context => {
                        const formatted = context.parsed.y !== undefined
                            ? context.parsed.y
                            : context.parsed;
                        const unit = context.dataset.label === "Submissions"
                            ? "submission(s)"
                            : context.dataset.label === "Count"
                                ? "item(s)"
                                : "";
                        return `${context.dataset.label || "Value"}: ${formatted} ${unit}`.trim();
                    }
                }
            }
        }
    };

    const valueLabelsPlugin = {
        id: "adminValueLabels",
        afterDatasetsDraw(chart) {
            const { ctx } = chart;
            ctx.save();
            ctx.fillStyle = ink;
            ctx.font = "600 12px 'Segoe UI', Arial, sans-serif";
            ctx.textAlign = "center";
            ctx.textBaseline = "bottom";
            for (const meta of chart.getSortedVisibleDatasetMetas()) {
                for (const bar of meta.data) {
                    const value = Number(meta.controller.getParsed(bar.index).y ?? 0);
                    const position = bar.tooltipPosition();
                    ctx.fillText(String(value), position.x, position.y - 8);
                }
            }
            ctx.restore();
        }
    };

    function refreshChartTheme() {
        ink = color("--chart-text", color("--ink", "#17303f"));
        line = color("--chart-grid", color("--line", "#d7e2e9"));
        blue = color("--chart-primary", color("--blue", "#3f7f9e"));
        accent = color("--chart-primary-hover", "#f0b429");
        chartSurface = color("--role-surface", "#ffffff");
        chartPalette = [1, 2, 3, 4, 5, 6].map(index => color(`--chart-palette-${index}`, blue));

        Chart.defaults.color = ink;
        for (const chart of chartInstances()) {
            const scales = chart.options.scales || {};
            for (const scale of Object.values(scales)) {
                if (scale.ticks) scale.ticks.color = ink;
                if (scale.grid) scale.grid.color = line;
            }
            const legend = chart.options.plugins?.legend;
            if (legend?.labels) legend.labels.color = ink;
            const tooltip = chart.options.plugins?.tooltip;
            if (tooltip) {
                tooltip.backgroundColor = color("--chart-tooltip", "#1d3442");
                tooltip.titleColor = color("--role-on-action", "#ffffff");
                tooltip.bodyColor = color("--role-on-action", "#ffffff");
            }

            const canvasId = chart.canvas?.id;
            if (canvasId === "delayChart" || canvasId === "roleChart") {
                chart.data.datasets.forEach(dataset => {
                    dataset.backgroundColor = canvasId === "roleChart" ? chartPalette.slice(0, 4) : chartPalette;
                    dataset.borderColor = chartSurface;
                });
            } else if (canvasId === "departmentTimeChart") {
                chart.data.datasets.forEach((dataset, index) => {
                    dataset.backgroundColor = index === 0 ? blue : accent;
                    dataset.hoverBackgroundColor = index === 0 ? accent : blue;
                });
            } else {
                chart.data.datasets.forEach(dataset => {
                    dataset.backgroundColor = blue;
                    dataset.hoverBackgroundColor = accent;
                });
            }
            chart.update("none");
        }
        for (const render of donutRenderers.values()) render();
    }

    window.addEventListener("madison88-theme-change", refreshChartTheme);

    function list(source, labelKey, valueKey) {
        return (Array.isArray(source) ? source : []).map(item => ({
            label: String(item[labelKey] ?? ""),
            value: Number(item[valueKey] ?? 0)
        }));
    }

    function showEmpty(canvas, message) {
        const holder = canvas.closest(".admin-chart-holder");
        if (!holder) return;
        canvas.hidden = true;
        holder.classList.add("is-empty");
        const label = document.createElement("p");
        label.className = "admin-chart-empty";
        label.setAttribute("role", "status");
        label.textContent = message;
        holder.appendChild(label);
    }

    function positionChartTooltip(tooltip, holder, event) {
        const rect = holder.getBoundingClientRect();
        const x = event?.clientX ?? rect.left + rect.width / 2;
        const y = event?.clientY ?? rect.top + rect.height / 2;
        const width = tooltip.offsetWidth || 180;
        const height = tooltip.offsetHeight || 42;
        const left = Math.min(Math.max(8, x - rect.left + 12), Math.max(8, rect.width - width - 8));
        const top = Math.min(Math.max(8, y - rect.top - height - 8), Math.max(8, rect.height - height - 8));
        tooltip.style.left = `${left}px`;
        tooltip.style.top = `${top}px`;
    }

    function renderDonut(canvas, items, chartId) {
        const holder = canvas.closest(".admin-chart-holder");
        if (!holder) return;

        const render = () => {
            canvas.hidden = true;
            holder.classList.add("admin-donut-holder");
            holder.querySelector(".admin-donut-svg")?.remove();
            holder.querySelector(".admin-donut-tooltip")?.remove();

            const total = items.reduce((sum, item) => sum + Math.max(0, item.value), 0);
            if (total <= 0) return;

            const svgNamespace = "http://www.w3.org/2000/svg";
            const svg = document.createElementNS(svgNamespace, "svg");
            svg.classList.add("admin-donut-svg");
            svg.setAttribute("viewBox", "0 0 260 260");
            svg.setAttribute("role", "img");
            const donutLabel = chartId === "roleChart"
                ? data.mode === "general" ? "Accounts by role" : "Accounts by department"
                : "Waiting causes";
            svg.setAttribute("aria-label", `${donutLabel}: ${total} total`);

            const tooltip = document.createElement("div");
            tooltip.className = "admin-donut-tooltip";
            tooltip.setAttribute("role", "status");
            tooltip.hidden = true;
            holder.append(svg, tooltip);

            const center = 130;
            const outerRadius = 94;
            const innerRadius = 55;
            let angle = -Math.PI / 2;

            const point = (radius, currentAngle) => ({
                x: center + radius * Math.cos(currentAngle),
                y: center + radius * Math.sin(currentAngle)
            });

            const showTooltip = (path, event) => {
                tooltip.textContent = path.dataset.tooltip || "";
                tooltip.hidden = false;
                positionChartTooltip(tooltip, holder, event);
            };
            const hideTooltip = () => { tooltip.hidden = true; };

            items.forEach((item, index) => {
                const value = Math.max(0, item.value);
                if (value <= 0) return;
                const sliceAngle = value / total * Math.PI * 2;
                const endAngle = angle + Math.max(sliceAngle, 0.0001);
                const outerStart = point(outerRadius, angle);
                const outerEnd = point(outerRadius, endAngle);
                const innerEnd = point(innerRadius, endAngle);
                const innerStart = point(innerRadius, angle);
                const largeArc = sliceAngle > Math.PI ? 1 : 0;
                const path = document.createElementNS(svgNamespace, "path");
                if (sliceAngle >= Math.PI * 2 - 0.0001) {
                    const outerMid = point(outerRadius, angle + Math.PI);
                    const innerMid = point(innerRadius, angle + Math.PI);
                    path.setAttribute("d", [
                        `M ${outerStart.x} ${outerStart.y}`,
                        `A ${outerRadius} ${outerRadius} 0 1 1 ${outerMid.x} ${outerMid.y}`,
                        `A ${outerRadius} ${outerRadius} 0 1 1 ${outerStart.x} ${outerStart.y}`,
                        `L ${innerStart.x} ${innerStart.y}`,
                        `A ${innerRadius} ${innerRadius} 0 1 0 ${innerMid.x} ${innerMid.y}`,
                        `A ${innerRadius} ${innerRadius} 0 1 0 ${innerStart.x} ${innerStart.y}`,
                        "Z"
                    ].join(" "));
                } else {
                    path.setAttribute("d", [
                        `M ${outerStart.x} ${outerStart.y}`,
                        `A ${outerRadius} ${outerRadius} 0 ${largeArc} 1 ${outerEnd.x} ${outerEnd.y}`,
                        `L ${innerEnd.x} ${innerEnd.y}`,
                        `A ${innerRadius} ${innerRadius} 0 ${largeArc} 0 ${innerStart.x} ${innerStart.y}`,
                        "Z"
                    ].join(" "));
                }
                path.setAttribute("fill", chartPalette[Math.min(index, chartPalette.length - 1)] || blue);
                path.setAttribute("stroke", chartSurface);
                path.setAttribute("stroke-width", "3");
                path.setAttribute("tabindex", "0");
                path.setAttribute("role", "img");
                const percent = (value * 100 / total).toFixed(1);
                path.dataset.tooltip = `${item.label}: ${value} (${percent}%)`;
                path.setAttribute("aria-label", path.dataset.tooltip);
                const title = document.createElementNS(svgNamespace, "title");
                title.textContent = path.dataset.tooltip;
                path.appendChild(title);
                path.addEventListener("pointerenter", event => showTooltip(path, event));
                path.addEventListener("pointermove", event => showTooltip(path, event));
                path.addEventListener("pointerleave", hideTooltip);
                path.addEventListener("focus", () => showTooltip(path));
                path.addEventListener("blur", hideTooltip);
                if (chartId === "roleChart") {
                    path.addEventListener("click", () => filterByRole(item.label));
                    path.addEventListener("keydown", event => {
                        if (event.key === "Enter" || event.key === " ") {
                            event.preventDefault();
                            filterByRole(item.label);
                        }
                    });
                }
                svg.appendChild(path);
                angle = endAngle;
            });

            const centerTotal = document.createElementNS(svgNamespace, "text");
            centerTotal.setAttribute("x", "130");
            centerTotal.setAttribute("y", "126");
            centerTotal.setAttribute("text-anchor", "middle");
            centerTotal.setAttribute("class", "admin-donut-total");
            centerTotal.textContent = String(total);
            svg.appendChild(centerTotal);

            const centerLabel = document.createElementNS(svgNamespace, "text");
            centerLabel.setAttribute("x", "130");
            centerLabel.setAttribute("y", "148");
            centerLabel.setAttribute("text-anchor", "middle");
            centerLabel.setAttribute("class", "admin-donut-center-label");
            centerLabel.textContent = chartId === "roleChart" ? "accounts" : "delays";
            svg.appendChild(centerLabel);
        };

        donutRenderers.set(chartId, render);
        render();
    }

    function renderTimeComparison(canvas, items) {
        const holder = canvas.closest(".admin-chart-holder");
        if (!holder) return;

        const render = () => {
            canvas.hidden = true;
            holder.classList.add("admin-svg-bar-holder");
            holder.classList.add("admin-svg-time-holder");
            holder.querySelector(".admin-svg-bar")?.remove();
            holder.querySelector(".admin-chart-svg-tooltip")?.remove();

            const maxValue = Math.max(1, ...items.flatMap(item => [item.active, item.waiting]));
            const tickStep = Math.max(1, Math.ceil(maxValue / 4));
            const scaleMax = tickStep * 4;
            const svgNamespace = "http://www.w3.org/2000/svg";
            const svg = document.createElementNS(svgNamespace, "svg");
            svg.classList.add("admin-svg-bar");
            svg.setAttribute("viewBox", "0 0 700 290");
            svg.setAttribute("role", "img");
            svg.setAttribute("aria-label", "Average active and waiting minutes by department");

            const tooltip = document.createElement("div");
            tooltip.className = "admin-chart-svg-tooltip";
            tooltip.setAttribute("role", "status");
            tooltip.hidden = true;
            holder.append(svg, tooltip);

            const left = 54;
            const top = 18;
            const plotWidth = 620;
            const plotHeight = 170;
            const bottom = top + plotHeight;
            const groupWidth = plotWidth / Math.max(1, items.length);
            const barWidth = Math.min(24, groupWidth * .25);
            const barGap = 4;

            const element = (name, attributes) => {
                const node = document.createElementNS(svgNamespace, name);
                for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
                svg.appendChild(node);
                return node;
            };
            const showTooltip = (bar, event) => {
                tooltip.textContent = bar.dataset.tooltip || "";
                tooltip.hidden = false;
                positionChartTooltip(tooltip, holder, event);
            };
            const hideTooltip = () => { tooltip.hidden = true; };

            for (let tick = 0; tick <= 4; tick++) {
                const value = tick * tickStep;
                const y = bottom - value / scaleMax * plotHeight;
                element("line", { x1: left, y1: y, x2: left + plotWidth, y2: y, stroke: line, "stroke-width": 1 });
                const label = element("text", { x: left - 8, y: y + 4, "text-anchor": "end", fill: ink, "font-size": 11 });
                label.textContent = String(value);
            }

            items.forEach((item, index) => {
                const groupStart = left + index * groupWidth;
                const groupCenter = groupStart + groupWidth / 2;
                const bars = [
                    { label: "Average active time", value: Math.max(0, item.active), color: blue },
                    { label: "Average waiting time", value: Math.max(0, item.waiting), color: accent }
                ];
                bars.forEach((barData, barIndex) => {
                    const height = barData.value > 0 ? Math.max(2, barData.value / scaleMax * plotHeight) : 1;
                    const x = groupCenter - barWidth - barGap / 2 + barIndex * (barWidth + barGap);
                    const y = bottom - height;
                    const bar = element("rect", {
                        x, y, width: barWidth, height,
                        rx: 4, fill: barData.color,
                        "data-tooltip": `${item.label} — ${barData.label}: ${barData.value.toFixed(1)} min`
                    });
                    bar.setAttribute("tabindex", "0");
                    bar.setAttribute("role", "img");
                    bar.setAttribute("aria-label", bar.getAttribute("data-tooltip"));
                    const title = document.createElementNS(svgNamespace, "title");
                    title.textContent = bar.getAttribute("data-tooltip");
                    bar.appendChild(title);
                    bar.addEventListener("pointerenter", event => showTooltip(bar, event));
                    bar.addEventListener("pointermove", event => showTooltip(bar, event));
                    bar.addEventListener("pointerleave", hideTooltip);
                    bar.addEventListener("focus", () => showTooltip(bar));
                    bar.addEventListener("blur", hideTooltip);
                    bar.addEventListener("click", () => filterByDepartment(item.label));
                    bar.addEventListener("keydown", event => {
                        if (event.key === "Enter" || event.key === " ") {
                            event.preventDefault();
                            filterByDepartment(item.label);
                        }
                    });
                });

                const label = element("text", {
                    x: groupCenter, y: bottom + 23, fill: ink, "font-size": 10,
                    "text-anchor": "end", transform: `rotate(-32 ${groupCenter} ${bottom + 23})`
                });
                label.textContent = item.label;
            });

            const legend = [
                { label: "Average active time", color: blue, x: 225, y: 285 },
                { label: "Average waiting time", color: accent, x: 430, y: 285 }
            ];
            legend.forEach(item => {
                element("rect", { x: item.x, y: item.y - 9, width: 10, height: 10, rx: 2, fill: item.color });
                const label = element("text", { x: item.x + 16, y: item.y, fill: ink, "font-size": 11 });
                label.textContent = item.label;
            });
        };

        donutRenderers.set("departmentTimeChart", render);
        render();
    }

    function renderDepartmentResponses(canvas, items, sourceLabel) {
        const holder = canvas.closest(".admin-chart-holder");
        if (!holder) return;

        const render = () => {
            canvas.hidden = true;
            holder.classList.add("admin-svg-bar-holder");
            holder.querySelector(".admin-svg-bar")?.remove();
            holder.querySelector(".admin-chart-svg-tooltip")?.remove();

            const total = items.reduce((sum, item) => sum + Math.max(0, item.value), 0);
            const maxValue = Math.max(1, ...items.map(item => Math.max(0, item.value)));
            const tickStep = Math.max(1, Math.ceil(maxValue / 4));
            const scaleMax = tickStep * 4;
            const namespace = "http://www.w3.org/2000/svg";
            const svg = document.createElementNS(namespace, "svg");
            svg.classList.add("admin-svg-bar");
            svg.setAttribute("viewBox", "0 0 700 260");
            svg.setAttribute("role", "img");
            svg.setAttribute("aria-label", `${sourceLabel} by department`);

            const tooltip = document.createElement("div");
            tooltip.className = "admin-chart-svg-tooltip";
            tooltip.setAttribute("role", "status");
            tooltip.hidden = true;
            holder.append(svg, tooltip);

            const left = 54;
            const top = 18;
            const plotWidth = 620;
            const plotHeight = 170;
            const bottom = top + plotHeight;
            const groupWidth = plotWidth / Math.max(1, items.length);
            const barWidth = Math.min(38, groupWidth * .48);

            const element = (name, attributes) => {
                const node = document.createElementNS(namespace, name);
                for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
                svg.appendChild(node);
                return node;
            };
            const showTooltip = (bar, event) => {
                tooltip.textContent = bar.dataset.tooltip || "";
                tooltip.hidden = false;
                positionChartTooltip(tooltip, holder, event);
            };
            const hideTooltip = () => { tooltip.hidden = true; };

            for (let tick = 0; tick <= 4; tick++) {
                const value = tick * tickStep;
                const y = bottom - value / scaleMax * plotHeight;
                element("line", { x1: left, y1: y, x2: left + plotWidth, y2: y, stroke: line, "stroke-width": 1 });
                const label = element("text", { x: left - 8, y: y + 4, "text-anchor": "end", fill: ink, "font-size": 11 });
                label.textContent = String(value);
            }

            items.forEach((item, index) => {
                const value = Math.max(0, item.value);
                const groupCenter = left + index * groupWidth + groupWidth / 2;
                const height = value > 0 ? Math.max(2, value / scaleMax * plotHeight) : 1;
                const bar = element("rect", {
                    x: groupCenter - barWidth / 2,
                    y: bottom - height,
                    width: barWidth,
                    height,
                    rx: 5,
                    fill: blue,
                    "data-tooltip": `${item.label}: ${value} response(s) (${total > 0 ? (value * 100 / total).toFixed(1) : "0.0"}% of ${sourceLabel})`
                });
                bar.setAttribute("tabindex", "0");
                bar.setAttribute("role", "img");
                bar.setAttribute("aria-label", bar.getAttribute("data-tooltip"));
                const title = document.createElementNS(namespace, "title");
                title.textContent = bar.getAttribute("data-tooltip");
                bar.appendChild(title);
                bar.addEventListener("pointerenter", event => showTooltip(bar, event));
                bar.addEventListener("pointermove", event => showTooltip(bar, event));
                bar.addEventListener("pointerleave", hideTooltip);
                bar.addEventListener("focus", () => showTooltip(bar));
                bar.addEventListener("blur", hideTooltip);
                bar.addEventListener("click", () => filterByDepartment(item.label));
                bar.addEventListener("keydown", event => {
                    if (event.key === "Enter" || event.key === " ") {
                        event.preventDefault();
                        filterByDepartment(item.label);
                    }
                });

                const valueLabel = element("text", {
                    x: groupCenter,
                    y: bottom - height - 7,
                    "text-anchor": "middle",
                    fill: ink,
                    "font-size": 11,
                    "font-weight": 700
                });
                valueLabel.textContent = String(value);

                const departmentLabel = element("text", {
                    x: groupCenter,
                    y: bottom + 23,
                    fill: ink,
                    "font-size": 10,
                    "text-anchor": "end",
                    transform: `rotate(-32 ${groupCenter} ${bottom + 23})`
                });
                departmentLabel.textContent = item.label;
            });
        };

        donutRenderers.set("departmentChart", render);
        render();
    }

    function installAdminTooltips() {
        const targets = document.querySelectorAll("[data-admin-tooltip]");
        if (!targets.length) return;

        const tooltip = document.createElement("div");
        tooltip.className = "admin-hover-tooltip";
        tooltip.setAttribute("role", "tooltip");
        tooltip.setAttribute("aria-hidden", "true");
        document.body.appendChild(tooltip);

        let activeTarget = null;

        function positionTooltip() {
            if (!activeTarget) return;

            const targetRect = activeTarget.getBoundingClientRect();
            const tooltipRect = tooltip.getBoundingClientRect();
            const gap = 10;
            const left = Math.min(
                Math.max(gap, targetRect.left + (targetRect.width - tooltipRect.width) / 2),
                window.innerWidth - tooltipRect.width - gap
            );
            const top = targetRect.top - tooltipRect.height - gap >= gap
                ? targetRect.top - tooltipRect.height - gap
                : Math.min(window.innerHeight - tooltipRect.height - gap, targetRect.bottom + gap);

            tooltip.style.left = `${left}px`;
            tooltip.style.top = `${Math.max(gap, top)}px`;
        }

        function showTooltip(target) {
            activeTarget = target;
            tooltip.textContent = target.dataset.adminTooltip || "";
            tooltip.setAttribute("aria-hidden", "false");
            tooltip.classList.add("is-visible");
            positionTooltip();
        }

        function hideTooltip(target) {
            if (target && activeTarget !== target) return;
            activeTarget = null;
            tooltip.classList.remove("is-visible");
            tooltip.setAttribute("aria-hidden", "true");
        }

        targets.forEach(target => {
            target.addEventListener("pointerenter", () => showTooltip(target));
            target.addEventListener("pointerleave", () => hideTooltip(target));
            target.addEventListener("focus", () => showTooltip(target));
            target.addEventListener("blur", () => hideTooltip(target));
        });

        window.addEventListener("resize", positionTooltip, { passive: true });
        window.addEventListener("scroll", positionTooltip, { passive: true });
    }

    const useValidationDepartments = data.mode === "supervisor" || data.mode === "manager";
    const departments = list(data.departments, "department", "responseCount");
    const departmentTitle = data.departmentChartTitle
        || (useValidationDepartments ? "Validations by department" : "Responses by department");
    const departmentSource = data.departmentChartSource || (data.mode === "manager" ? "manager" : data.mode === "supervisor" ? "supervisor" : "employee");
    const departmentSourceLabel = departmentSource === "overall"
        ? "all responses"
        : departmentSource === "manager"
        ? "manager submissions"
        : departmentSource === "supervisor"
            ? "supervisor submissions"
            : "employee responses";
    const heading = document.getElementById("departmentChartTitle");
    if (heading) heading.textContent = departmentTitle;

    const departmentCanvas = document.getElementById("departmentChart");
    if (departmentCanvas) {
        if (departments.length === 0 || departments.every(item => item.value <= 0)) {
            showEmpty(departmentCanvas, useValidationDepartments
                ? `No ${departmentSourceLabel} by department yet.`
                : `No ${departmentSourceLabel} by department yet.`);
        } else {
        renderDepartmentResponses(departmentCanvas, departments, departmentSourceLabel);
        }
    }

    const departmentTime = (Array.isArray(data.timeByDepartment) ? data.timeByDepartment : []).map(item => ({
        label: String(item.department ?? ""),
        active: Number(item.activeMinutes ?? 0),
        waiting: Number(item.waitingMinutes ?? 0)
    }));
    const departmentTimeCanvas = document.getElementById("departmentTimeChart");
    if (departmentTimeCanvas) {
        if (departmentTime.length === 0 || departmentTime.every(item => item.active <= 0 && item.waiting <= 0)) {
            showEmpty(departmentTimeCanvas, "No active or waiting-time data is available by department yet.");
        } else {
        renderTimeComparison(departmentTimeCanvas, departmentTime);
        }
    }

    const delay = list(data.delayCauses, "label", "value");
    const delayCanvas = document.getElementById("delayChart");
    if (delayCanvas) {
        if (delay.length === 0 || delay.every(item => item.value <= 0)) {
            showEmpty(delayCanvas, "No employee waiting or delay causes recorded yet.");
        } else {
        renderDonut(delayCanvas, delay, "delayChart");
        }
    }

    const roles = list(data.roles, "label", "value");
    const roleCanvas = document.getElementById("roleChart");
    if (roleCanvas) {
        if (roles.length === 0 || roles.every(item => item.value <= 0)) {
            showEmpty(roleCanvas, "No accounts by role yet.");
        } else {
        renderDonut(roleCanvas, roles, "roleChart");
        }
    }

    installAdminTooltips();
})();
