// TASK-036 (ADR-005): mã của Pages/ARR/Import.cshtml, trước đây là script nội tuyến.
(() => {
    // SP-13: báo ngay trên trình duyệt khi tệp vượt giới hạn 5 MiB, không gửi tệp lên máy chủ.
    const form = document.getElementById('arr-preview-form');
    form.addEventListener('submit', event => {
        const file = form.querySelector('input[type=file]').files[0];
        if (file && file.size > Number(form.dataset.maxBytes)) {
            event.preventDefault();
            alert('Tệp "' + file.name + '" vượt giới hạn 5 MiB. Hãy chia tệp và xem trước từng phần.');
        }
    });
})();
