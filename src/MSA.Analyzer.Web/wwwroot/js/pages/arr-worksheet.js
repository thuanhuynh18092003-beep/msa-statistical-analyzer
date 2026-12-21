// TASK-036 (ADR-005): mã của Pages/ARR/Worksheet.cshtml, trước đây là script nội tuyến.
const worksheet = document.getElementById('arr-worksheet');
let dirty = worksheet.dataset.draft === 'true';
const analyze = document.querySelector('#arr-analyze-form button');
worksheet.addEventListener('change', () => {
    dirty = true;
    if (analyze) analyze.disabled = true;
});
worksheet.addEventListener('submit', () => { dirty = false; });
window.addEventListener('beforeunload', event => {
    if (dirty) {
        event.preventDefault();
        event.returnValue = '';
    }
});
