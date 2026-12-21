// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

// TASK-036 (ADR-005 §4.1 quy tắc 2): xác nhận trước khi gửi biểu mẫu có data-confirm (thay thuộc tính onsubmit="return confirm(...)").
document.addEventListener('submit', event => {
    const form = event.target;
    if (form instanceof HTMLFormElement && form.dataset.confirm && !confirm(form.dataset.confirm)) event.preventDefault();
});
