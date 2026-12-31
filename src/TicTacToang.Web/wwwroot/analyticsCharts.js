window.analyticsCharts = (() => {
    const charts = new Map();
    const palette = ["#70b7ff", "#9b6dff", "#62dfb2", "#ffb660", "#ff748f"];
    const baseOptions = {
        responsive: true,
        maintainAspectRatio: false,
        plugins: {
            legend: { labels: { color: "#c9d5f3", usePointStyle: true } },
            tooltip: { backgroundColor: "#121b3c", titleColor: "#ffffff", bodyColor: "#dbe7ff" }
        },
        scales: {
            x: { ticks: { color: "#9aa9ce" }, grid: { color: "rgba(148,166,231,.1)" } },
            y: { ticks: { color: "#9aa9ce" }, grid: { color: "rgba(148,166,231,.1)" }, beginAtZero: true }
        }
    };

    function replace(canvasId, configuration) {
        const canvas = document.getElementById(canvasId);
        if (!canvas || !window.Chart) return;
        charts.get(canvasId)?.destroy();
        charts.set(canvasId, new window.Chart(canvas, configuration));
    }

    function renderRevenue(canvasId, points, kind) {
        const months = [...new Set(points.map(point => point.month))].sort();
        const arenas = [...new Set(points.map(point => point.tenantName))].sort();
        if (kind === "doughnut") {
            const totals = arenas.map(arena => points.filter(point => point.tenantName === arena)
                .reduce((sum, point) => sum + point.grossRevenue, 0));
            replace(canvasId, {
                type: "doughnut",
                data: { labels: arenas, datasets: [{ data: totals, backgroundColor: arenas.map((_, index) => palette[index % palette.length]) }] },
                options: { responsive: true, maintainAspectRatio: false, plugins: { ...baseOptions.plugins,
                    title: { display: true, text: "Gross payments by arena (before refunds)", color: "#eef3ff" } } }
            });
            return;
        }
        const datasets = arenas.map((arena, index) => ({
            label: arena,
            data: months.map(month => points.find(point => point.month === month && point.tenantName === arena)?.netRevenue ?? 0),
            borderColor: palette[index % palette.length],
            backgroundColor: `${palette[index % palette.length]}99`,
            borderWidth: 2,
            borderRadius: kind === "bar" ? 5 : 0,
            tension: .32,
            fill: false
        }));
        replace(canvasId, { type: kind, data: { labels: months, datasets }, options: { ...baseOptions, plugins: { ...baseOptions.plugins, title: { display: true, text: "Net revenue", color: "#eef3ff" } } } });
    }

    function renderSiteActivity(canvasId, days) {
        replace(canvasId, {
            type: "line",
            data: {
                labels: days.map(day => day.date.slice(8, 10)),
                datasets: [
                    { label: "Unique visitors", data: days.map(day => day.uniqueVisitors), borderColor: "#70b7ff", backgroundColor: "rgba(112,183,255,.16)", fill: true, tension: .3, borderWidth: 2 },
                    { label: "Visits", data: days.map(day => day.visits), borderColor: "#62dfb2", backgroundColor: "rgba(98,223,178,.08)", fill: false, tension: .3, borderWidth: 2 }
                ]
            },
            options: { ...baseOptions, plugins: { ...baseOptions.plugins, title: { display: true, text: "Daily activity", color: "#eef3ff" } } }
        });
    }

    function dispose(canvasId) { charts.get(canvasId)?.destroy(); charts.delete(canvasId); }
    return { renderRevenue, renderSiteActivity, dispose };
})();
