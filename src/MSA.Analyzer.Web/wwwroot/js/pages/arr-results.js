// TASK-036 (ADR-005): mã của Pages/ARR/Results.cshtml (biểu đồ Chart.js), trước đây là script nội tuyến.
(() => {
    // Chiều rộng tối thiểu khung biểu đồ theo số người đánh giá (trước đây là thuộc tính style động): đặt qua CSSOM từ data-min-width.
    const box = document.getElementById('arr-chart-box');
    if (box && box.dataset.minWidth) box.style.minWidth = Number(box.dataset.minWidth) + 'px';
    if (typeof Chart !== 'function') return;
    const percent = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 2 });
    new Chart(document.getElementById('arr-chart'), {
        type: 'bar',
        data: JSON.parse(document.getElementById('arr-chart-data').textContent),
        options: {
            locale: 'vi-VN',
            maintainAspectRatio: false,
            scales: { y: { min: 0, max: 100, ticks: { callback: value => percent.format(value) + '%' } } },
            plugins: { tooltip: { callbacks: { label: item => item.dataset.label + ': ' + percent.format(item.parsed.y) + '%' } } }
        }
    });
})();
