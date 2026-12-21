// TASK-036 (ADR-005): mã của Pages/Dashboard/Index.cshtml (biểu đồ Chart.js), trước đây là script nội tuyến.
// Dữ liệu biểu đồ đọc từ <script type="application/json"> (đã được JsonSerializer thoát), không còn chèn vào mã script.
(() => {
    const read = id => JSON.parse(document.getElementById(id).textContent);
    const typeData = read('dashboard-type-data');
    const statusData = read('dashboard-status-data');
    const activityData = read('dashboard-activity-data');
    const baseOptions = { responsive: true, maintainAspectRatio: false, plugins: { legend: { position: 'bottom', labels: { usePointStyle: true, boxWidth: 8 } } } };
    new Chart(document.getElementById('typeChart'), { type: 'doughnut', data: { labels: typeData.map(x => x.label), datasets: [{ data: typeData.map(x => x.value), backgroundColor: ['#2685cc', '#735db3'], borderWidth: 0 }] }, options: baseOptions });
    new Chart(document.getElementById('statusChart'), { type: 'doughnut', data: { labels: statusData.map(x => x.label), datasets: [{ data: statusData.map(x => x.value), backgroundColor: ['#e2a93b', '#37b8d4', '#38a375', '#64748b'], borderWidth: 0 }] }, options: baseOptions });
    new Chart(document.getElementById('activityChart'), { type: 'bar', data: { labels: activityData.map(x => x.label), datasets: [{ label: 'Nghiên cứu', data: activityData.map(x => x.value), backgroundColor: '#2685cc', borderRadius: 5 }] }, options: { ...baseOptions, scales: { y: { beginAtZero: true, ticks: { precision: 0 } }, x: { grid: { display: false }, ticks: { maxRotation: 45, minRotation: 45 } } }, plugins: { legend: { display: false } } } });
})();
