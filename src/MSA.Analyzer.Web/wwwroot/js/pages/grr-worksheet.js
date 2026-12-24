// TASK-036 (ADR-005): mã của Pages/GRR/Worksheet.cshtml, trước đây là script nội tuyến. Gồm lớp chặn phía trình duyệt
// SP-01/BUG-013 (số trường, data-max-fields) và SP-13/BUG-016 (kích thước tệp, data-max-bytes).
(() => {
    const form = document.getElementById('worksheet-form');
    const inputs = [...form.querySelectorAll('.measurement')];
    const state = document.getElementById('save-state');
    const reload = document.getElementById('reload');
    let dirty = form.dataset.unsavedDraft === 'true';
    let submitting = false;

    form.addEventListener('input', event => {
        if (!event.target.matches('.measurement')) return;
        dirty = true;
        state.textContent = 'Thay đổi chưa lưu';
        // TASK-034: nút Phân tích không có khi người dùng không có quyền analysis.run.
        const analyzeButton = document.querySelector('#analyze-form button');
        if (analyzeButton) analyzeButton.disabled = true;
        document.getElementById('completed-count').textContent = inputs.filter(input => input.value.trim()).length;
    });
    const blockIfDirty = event => {
        if (!dirty) return false;
        event.preventDefault();
        alert('Hãy lưu bản nháp hoặc tải lại trang trước khi tiếp tục.');
        return true;
    };
    form.addEventListener('submit', event => {
        const validating = event.submitter?.id === 'validate';
        if (validating && blockIfDirty(event)) return;
        const maxFields = Number(form.dataset.maxFields);
        if (!validating && form.querySelectorAll('[name]').length > maxFields) {
            // SP-01: không gửi biểu mẫu vượt giới hạn máy chủ, giữ nguyên dữ liệu đã gõ trên trang.
            event.preventDefault();
            state.textContent = 'Chưa lưu: bảng vượt giới hạn số ô';
            alert('Bảng có ' + inputs.length.toLocaleString('vi-VN') + ' ô, vượt giới hạn lưu một lần (' +
                (maxFields - 32).toLocaleString('vi-VN') + ' ô). Dữ liệu chưa được gửi và vẫn còn trên trang. ' +
                'Hãy điều chỉnh cấu hình nghiên cứu (tối đa ' + (maxFields - 32).toLocaleString('vi-VN') + ' dòng).');
            return;
        }
        submitting = true;
        state.textContent = validating ? 'Đang kiểm tra...' : 'Đang lưu...';
    });
    // DEV-FIX-034A (BUG-050): form Xem trước chỉ có khi người dùng có quyền worksheet.import.
    const importForm = document.getElementById('import-form');
    importForm?.addEventListener('submit', event => {
        // SP-13: báo ngay trên trình duyệt khi tệp vượt giới hạn, không gửi tệp lên máy chủ.
        const file = importForm.querySelector('input[type=file]').files[0];
        if (file && file.size > Number(importForm.dataset.maxBytes)) {
            event.preventDefault();
            event.stopImmediatePropagation();
            alert('Tệp "' + file.name + '" vượt giới hạn 2 MB. Hãy chọn tệp nhỏ hơn hoặc chia tệp.');
        }
    });
    for (const id of ['import-form', 'analyze-form'])
        document.getElementById(id)?.addEventListener('submit', blockIfDirty);

    window.addEventListener('beforeunload', event => {
        if (dirty && !submitting) {
            event.preventDefault();
            event.returnValue = '';
        }
    });
    for (const link of [reload, document.getElementById('analysis-history')]) {
        link.addEventListener('click', event => {
            if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
            if (dirty && !confirm('Bỏ các thay đổi chưa lưu?')) {
                event.preventDefault();
                return;
            }
            dirty = false;
        });
    }
    document.getElementById('generate').addEventListener('click', () => {
        if (dirty && !confirm('Tạo lại dòng sẽ bỏ các thay đổi chưa lưu. Tiếp tục?')) return;
        dirty = false;
        location.assign(reload.href);
    });
})();
