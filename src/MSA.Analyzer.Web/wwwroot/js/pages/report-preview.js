// TASK-036 (ADR-005): mã của Pages/Reports/Preview.cshtml, trước đây là script nội tuyến.
document.getElementById('print-report').addEventListener('click', () => window.print());
