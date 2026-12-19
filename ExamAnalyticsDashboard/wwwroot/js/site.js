(() => {
    'use strict';

    // 1. Offline Chart.js typography & palette defaults
    if (typeof window.Chart !== 'undefined') {
        Chart.defaults.font.family = 'system-ui, -apple-system, "Segoe UI", "Inter", sans-serif';
        Chart.defaults.font.size = 12;
        Chart.defaults.color = '#64748B';
        Chart.defaults.borderColor = '#E2E8F0';
    }

    // 2. Interactive drag-and-drop file upload zones
    function formatFileSize(bytes) {
        if (!Number.isFinite(bytes) || bytes <= 0) return '';
        if (bytes < 1024) return `${bytes} B`;
        if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1).replace('.', ',')} KB`;
        return `${(bytes / (1024 * 1024)).toFixed(2).replace('.', ',')} MB`;
    }

    document.querySelectorAll('[data-dropzone]').forEach((zone) => {
        const inputSelector = zone.getAttribute('data-dropzone-input');
        const input = inputSelector
            ? document.querySelector(inputSelector)
            : zone.querySelector('input[type="file"]');
        const label = zone.querySelector('[data-dropzone-filename]');

        if (!input) return;

        const updateSelectedFile = (file) => {
            if (!label) return;
            if (file) {
                const sizeText = formatFileSize(file.size);
                label.textContent = sizeText ? `${file.name} (${sizeText})` : file.name;
                label.hidden = false;
            } else {
                label.textContent = '';
                label.hidden = true;
            }
        };

        zone.addEventListener('click', (e) => {
            if (e.target === input) return;
            input.click();
        });

        zone.addEventListener('keydown', (e) => {
            if (e.key === 'Enter' || e.key === ' ') {
                e.preventDefault();
                input.click();
            }
        });

        input.addEventListener('change', () => {
            updateSelectedFile(input.files && input.files[0] ? input.files[0] : null);
        });

        ['dragenter', 'dragover'].forEach((evt) => {
            zone.addEventListener(evt, (e) => {
                e.preventDefault();
                e.stopPropagation();
                zone.classList.add('is-dragover');
            });
        });

        ['dragleave', 'dragend'].forEach((evt) => {
            zone.addEventListener(evt, (e) => {
                e.preventDefault();
                e.stopPropagation();
                zone.classList.remove('is-dragover');
            });
        });

        zone.addEventListener('drop', (e) => {
            e.preventDefault();
            e.stopPropagation();
            zone.classList.remove('is-dragover');

            const files = e.dataTransfer && e.dataTransfer.files;
            if (!files || files.length === 0) return;

            try {
                const dt = new DataTransfer();
                dt.items.add(files[0]);
                input.files = dt.files;
            } catch {
                // Fallback if DataTransfer constructor is restricted
            }
            updateSelectedFile(files[0]);
            input.dispatchEvent(new Event('change', { bubbles: true }));
        });
    });

    // 3. Expandable table detail rows (e.g., DropAlerts student history)
    document.querySelectorAll('[data-expand-target]').forEach((btn) => {
        btn.addEventListener('click', () => {
            const targetId = btn.getAttribute('data-expand-target');
            if (!targetId) return;
            const detailRow = document.getElementById(targetId);
            if (!detailRow) return;

            const isOpen = !detailRow.hidden;
            detailRow.hidden = isOpen;
            btn.setAttribute('aria-expanded', String(!isOpen));

            const parentRow = btn.closest('tr');
            if (parentRow) {
                parentRow.classList.toggle('is-expanded', !isOpen);
            }

            if (!isOpen) {
                detailRow.dispatchEvent(new CustomEvent('ed:expand', { bubbles: true }));
            }
        });
    });

    // 4. Confirmation prompts & import form validation/loading state
    document.addEventListener('submit', (e) => {
        const form = e.target;
        if (!(form instanceof HTMLFormElement)) return;
        const msg = form.getAttribute('data-confirm');
        if (msg && !window.confirm(msg)) {
            e.preventDefault();
            return;
        }

        if (form.hasAttribute('data-import-form')) {
            const fileInput = form.querySelector('input[type="file"]');
            const errBox = form.querySelector('[data-import-client-error]');
            if (fileInput && (!fileInput.files || fileInput.files.length === 0)) {
                e.preventDefault();
                if (errBox) errBox.hidden = false;
                return;
            }
            if (errBox) errBox.hidden = true;
        }

        const submitBtn = form.querySelector('button[type="submit"][data-loading-text]');
        if (submitBtn) {
            const loadingText = submitBtn.getAttribute('data-loading-text');
            submitBtn.disabled = true;
            const span = submitBtn.querySelector('span');
            if (span && loadingText) {
                span.textContent = loadingText;
            }
        }
    });

    // Clear inline client error when a file is chosen
    document.querySelectorAll('[data-import-form] input[type="file"]').forEach((input) => {
        input.addEventListener('change', () => {
            const form = input.closest('[data-import-form]');
            const errBox = form ? form.querySelector('[data-import-client-error]') : null;
            if (errBox && input.files && input.files.length > 0) {
                errBox.hidden = true;
            }
        });
    });
})();
