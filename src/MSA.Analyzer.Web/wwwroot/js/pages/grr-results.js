// TASK-036 (ADR-005): mã của Pages/GRR/Results.cshtml (biểu đồ Chart.js), trước đây là script nội tuyến.
(() => {
    const canvas = document.getElementById('grr-components');
    if (!canvas || typeof Chart !== 'function') return;
    const formatter = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 4 });
    new Chart(canvas, {
        type: 'bar',
        data: JSON.parse(document.getElementById('grr-chart-data').textContent),
        options: {
            locale: 'vi-VN',
            scales: { y: { beginAtZero: true, ticks: { callback: value => formatter.format(value) + '%' } } },
            plugins: { tooltip: { callbacks: { label: item => item.dataset.label + ': ' + formatter.format(item.parsed.y) + '%' } } }
        }
    });
})();
