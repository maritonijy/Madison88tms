(() => {
    "use strict";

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
    let chartPalette = [1, 2, 3, 4, 5, 6].map(index => color(`--chart-palette-${index}`, blue));
    const chartInstances = () => Object.values(Chart.instances || {});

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
                    dataset.backgroundColor = canvasId === "roleChart" ? chartPalette.slice(0, 3) : chartPalette;
                });
            } else {
                chart.data.datasets.forEach(dataset => {
                    dataset.backgroundColor = blue;
                    dataset.hoverBackgroundColor = accent;
                });
            }
            chart.update("none");
        }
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
    const departments = useValidationDepartments
        ? list(data.validationDepartments, "department", "submissionCount")
        : list(data.departments, "department", "responseCount");
    const departmentTitle = useValidationDepartments ? "Validations by department" : "Responses by department";
    const heading = document.getElementById("departmentChartTitle");
    if (heading) heading.textContent = departmentTitle;

    const departmentCanvas = document.getElementById("departmentChart");
    if (departmentCanvas) {
        if (departments.length === 0 || departments.every(item => item.value <= 0)) {
            showEmpty(departmentCanvas, useValidationDepartments
                ? "No validation submissions by department yet."
                : "No employee responses by department yet.");
        } else {
        new Chart(departmentCanvas, {
            type: "bar",
            data: {
                labels: departments.map(item => item.label),
                datasets: [{
                    label: "Count",
                    data: departments.map(item => item.value),
                    backgroundColor: blue,
                    hoverBackgroundColor: accent,
                    borderRadius: 5,
                    maxBarThickness: 38
                }]
            },
            options: {
                ...common,
                scales: {
                    x: { grid: { display: false }, ticks: { color: ink } },
                    y: { beginAtZero: true, ticks: { precision: 0, color: ink }, grid: { color: line } }
                }
            },
            plugins: [valueLabelsPlugin]
        });
        }
    }

    const daily = list(data.daily, "label", "value");
    const dailyCanvas = document.getElementById("dailyChart");
    if (dailyCanvas) {
        if (daily.length === 0 || daily.every(item => item.value <= 0)) {
            showEmpty(dailyCanvas, "No employee submissions recorded in the last 14 days.");
        } else {
        const dailyPeak = Math.max(1, ...daily.map(item => item.value));
        new Chart(dailyCanvas, {
            type: "bar",
            data: {
                labels: daily.map(item => item.label),
                datasets: [{
                    label: "Submissions",
                    data: daily.map(item => item.value),
                    backgroundColor: blue,
                    hoverBackgroundColor: accent,
                    borderRadius: 6,
                    maxBarThickness: 48
                }]
            },
            options: {
                ...common,
                layout: { padding: { top: 22 } },
                plugins: {
                    ...common.plugins,
                    legend: { display: false }
                },
                scales: {
                    x: { grid: { display: false }, ticks: { color: ink, maxRotation: 0, autoSkip: true } },
                    y: { beginAtZero: true, suggestedMax: dailyPeak + 1, ticks: { precision: 0, color: ink }, grid: { color: line } }
                }
            },
            plugins: [valueLabelsPlugin]
        });
        }
    }

    const delay = list(data.delayCauses, "label", "value");
    const delayCanvas = document.getElementById("delayChart");
    if (delayCanvas) {
        if (delay.length === 0 || delay.every(item => item.value <= 0)) {
            showEmpty(delayCanvas, "No employee waiting or delay causes recorded yet.");
        } else {
        new Chart(delayCanvas, {
            type: "doughnut",
            data: {
                labels: delay.map(item => item.label),
                datasets: [{
                    data: delay.map(item => item.value),
                    backgroundColor: chartPalette,
                    borderWidth: 2,
                    hoverOffset: 10,
                    hoverBorderWidth: 3
                }]
            },
            options: {
                ...common,
                cutout: "58%",
                plugins: {
                    ...common.plugins,
                    legend: {
                        display: true,
                        position: "bottom",
                        labels: { color: ink, boxWidth: 10, boxHeight: 10 }
                    }
                }
            }
        });
        }
    }

    const roles = list(data.roles, "label", "value");
    const roleCanvas = document.getElementById("roleChart");
    if (roleCanvas) {
        if (roles.length === 0 || roles.every(item => item.value <= 0)) {
            showEmpty(roleCanvas, "No accounts by role yet.");
        } else {
        new Chart(roleCanvas, {
            type: "doughnut",
            data: {
                labels: roles.map(item => item.label),
                datasets: [{
                    data: roles.map(item => item.value),
                    backgroundColor: chartPalette.slice(0, 3),
                    borderWidth: 2,
                    hoverOffset: 10,
                    hoverBorderWidth: 3
                }]
            },
            options: {
                ...common,
                cutout: "58%",
                plugins: {
                    ...common.plugins,
                    legend: {
                        display: true,
                        position: "bottom",
                        labels: { color: ink, boxWidth: 10, boxHeight: 10 }
                    }
                }
            }
        });
        }
    }

    installAdminTooltips();
})();
