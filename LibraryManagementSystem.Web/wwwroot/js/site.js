(() => {
    const STORAGE_KEY = 'lms-theme';

    function getCurrentTheme() {
        return document.documentElement.getAttribute('data-bs-theme') === 'dark' ? 'dark' : 'light';
    }

    function updateToggleUi(theme) {
        const toggleButtons = document.querySelectorAll('[data-theme-toggle]');
        const isDark = theme === 'dark';
        const nextActionLabel = isDark ? 'Switch to light mode' : 'Switch to dark mode';

        toggleButtons.forEach((btn) => {
            btn.setAttribute('aria-pressed', String(isDark));
            btn.setAttribute('aria-label', nextActionLabel);
            btn.setAttribute('data-bs-title', nextActionLabel);

            const tooltipInstance = window.bootstrap?.Tooltip?.getInstance(btn);
            if (tooltipInstance) {
                btn.setAttribute('data-bs-original-title', nextActionLabel);
                tooltipInstance.setContent({ '.tooltip-inner': nextActionLabel });
            } else {
                btn.setAttribute('title', nextActionLabel);
            }

            const sunIcon = btn.querySelector('[data-theme-icon="sun"]');
            const moonIcon = btn.querySelector('[data-theme-icon="moon"]');
            if (sunIcon && moonIcon) {
                sunIcon.classList.toggle('d-none', !isDark);
                moonIcon.classList.toggle('d-none', isDark);
            }
        });
    }

    function initTopBarTooltips() {
        if (!window.bootstrap?.Tooltip) {
            return;
        }

        document.querySelectorAll('.lms-topbar [data-bs-toggle="tooltip"]').forEach((el) => {
            window.bootstrap.Tooltip.getOrCreateInstance(el, {
                trigger: 'hover focus'
            });
        });
    }

    function applyTheme(theme) {
        document.documentElement.setAttribute('data-bs-theme', theme);
        try {
            localStorage.setItem(STORAGE_KEY, theme);
        } catch {
            // Ignore storage errors in restricted browsing modes.
        }
        updateToggleUi(theme);
    }

    function updateBadge(unreadCount) {
        const badge = document.getElementById('notificationBadge');
        if (!badge) {
            return;
        }

        if (unreadCount > 0) {
            badge.textContent = unreadCount > 99 ? '99+' : String(unreadCount);
            badge.classList.remove('d-none');
        } else {
            badge.textContent = '0';
            badge.classList.add('d-none');
        }
    }

    function prependNotificationToDropdown(payload) {
        const list = document.getElementById('notificationDropdownList');
        if (!list) {
            return;
        }

        const placeholder = document.getElementById('notificationEmptyPlaceholder');
        if (placeholder) {
            placeholder.remove();
        }

        const item = document.createElement('a');
        item.href = payload.openUrl || '/Notifications';
        item.className = 'list-group-item list-group-item-action py-2 px-3 fw-semibold';

        const header = document.createElement('div');
        header.className = 'd-flex justify-content-between align-items-start gap-2';

        const titleSpan = document.createElement('span');
        titleSpan.className = 'small';
        titleSpan.textContent = payload.title || 'Notification';

        const newBadge = document.createElement('span');
        newBadge.className = 'badge rounded-pill text-bg-primary flex-shrink-0';
        newBadge.textContent = 'New';

        header.appendChild(titleSpan);
        header.appendChild(newBadge);

        const messageDiv = document.createElement('div');
        messageDiv.className = 'small text-muted-accessible lms-notification-msg';
        messageDiv.textContent = payload.message || '';

        const dateDiv = document.createElement('div');
        dateDiv.className = 'text-muted-accessible';
        dateDiv.style.fontSize = '0.72rem';
        dateDiv.textContent = payload.createdAtEat || '';

        item.appendChild(header);
        item.appendChild(messageDiv);
        item.appendChild(dateDiv);

        list.prepend(item);

        while (list.children.length > 5) {
            list.lastElementChild.remove();
        }
    }

    function showLiveToast(payload) {
        const container = document.getElementById('liveToastContainer');
        if (!container || typeof bootstrap === 'undefined') {
            return;
        }

        const toastEl = document.createElement('div');
        toastEl.className = 'toast border-0 shadow';
        toastEl.setAttribute('role', 'status');

        const header = document.createElement('div');
        header.className = 'toast-header';

        const title = document.createElement('strong');
        title.className = 'me-auto';
        title.textContent = payload.title || 'New Notification';

        const time = document.createElement('small');
        time.textContent = 'Just now';

        const closeBtn = document.createElement('button');
        closeBtn.type = 'button';
        closeBtn.className = 'btn-close';
        closeBtn.setAttribute('data-bs-dismiss', 'toast');
        closeBtn.setAttribute('aria-label', 'Close');

        header.appendChild(title);
        header.appendChild(time);
        header.appendChild(closeBtn);

        const body = document.createElement('div');
        body.className = 'toast-body small';

        const link = document.createElement('a');
        link.href = payload.openUrl || '/Notifications';
        link.className = 'text-decoration-none d-block';
        link.textContent = payload.message || '';
        body.appendChild(link);

        toastEl.appendChild(header);
        toastEl.appendChild(body);
        container.appendChild(toastEl);

        const toast = new bootstrap.Toast(toastEl, { delay: 6000 });
        toastEl.addEventListener('hidden.bs.toast', () => toastEl.remove());
        toast.show();
    }

    function initNotifications() {
        const bellRoot = document.getElementById('notificationBellRoot');
        if (!bellRoot) {
            return;
        }

        const markAllForm = document.getElementById('bellMarkAllReadForm');
        if (markAllForm) {
            markAllForm.addEventListener('submit', async (e) => {
                e.preventDefault();
                const formData = new FormData(markAllForm);
                const response = await fetch(markAllForm.action, {
                    method: 'POST',
                    body: formData,
                    headers: { 'X-Requested-With': 'XMLHttpRequest' }
                });
                if (response.ok) {
                    updateBadge(0);
                    const list = document.getElementById('notificationDropdownList');
                    if (list) {
                        list.querySelectorAll('.fw-semibold').forEach((el) => el.classList.remove('fw-semibold'));
                        list.querySelectorAll('.badge.text-bg-primary').forEach((el) => el.remove());
                    }
                }
            });
        }

        if (typeof signalR === 'undefined') {
            return;
        }

        const connection = new signalR.HubConnectionBuilder()
            .withUrl('/hubs/notifications')
            .withAutomaticReconnect()
            .build();

        connection.on('ReceiveNotification', (payload) => {
            updateBadge(payload.unreadCount ?? 1);
            prependNotificationToDropdown(payload);
            showLiveToast(payload);
        });

        connection.start().catch(() => {
            // Keep UI functional even if WebSocket/SignalR connection cannot be established.
        });
    }

    function initCoverImageFallbacks() {
        document.querySelectorAll('img[data-fallback-src]').forEach((img) => {
            const applyFallback = () => {
                if (img.dataset.fallbackApplied === '1') {
                    return;
                }
                const fallback = img.getAttribute('data-fallback-src');
                if (fallback) {
                    img.dataset.fallbackApplied = '1';
                    img.src = fallback;
                }
            };

            img.addEventListener('error', applyFallback);
            if (img.loading !== 'lazy' && img.complete && img.naturalWidth === 0) {
                applyFallback();
            }
        });
    }

    function initDesktopSidebarToggle() {
        const shell = document.querySelector('.lms-shell');
        const toggleBtn = document.querySelector('[data-sidebar-collapse]');
        if (!shell || !toggleBtn) {
            return;
        }

        const SIDEBAR_KEY = 'lms-sidebar-collapsed';
        try {
            if (localStorage.getItem(SIDEBAR_KEY) === '1') {
                shell.classList.add('lms-sidebar-collapsed');
                toggleBtn.setAttribute('aria-expanded', 'false');
            }
        } catch {
            // Ignore storage errors in restricted browsing modes.
        }

        toggleBtn.addEventListener('click', () => {
            const collapsed = shell.classList.toggle('lms-sidebar-collapsed');
            toggleBtn.setAttribute('aria-expanded', String(!collapsed));
            try {
                localStorage.setItem(SIDEBAR_KEY, collapsed ? '1' : '0');
            } catch {
                // Ignore storage errors.
            }
        });
    }

    function initFormLoadingStates() {
        document.querySelectorAll('form[method="post"]').forEach((form) => {
            if (form.id === 'bellMarkAllReadForm') {
                return;
            }

            form.addEventListener('submit', (e) => {
                if (e.defaultPrevented) {
                    return;
                }

                const confirmMessage = form.getAttribute('data-confirm-message');
                if (confirmMessage && !window.confirm(confirmMessage)) {
                    e.preventDefault();
                    return;
                }

                if (typeof form.checkValidity === 'function' && !form.hasAttribute('novalidate') && !form.checkValidity()) {
                    return;
                }

                if (window.jQuery && window.jQuery(form).data('validator') && !window.jQuery(form).valid()) {
                    return;
                }

                const submitter = e.submitter || form.querySelector('button[type="submit"], input[type="submit"]');
                if (!submitter || submitter.dataset.loadingApplied === '1') {
                    return;
                }

                submitter.dataset.loadingApplied = '1';
                submitter.classList.add('lms-btn-loading');
                submitter.setAttribute('aria-busy', 'true');

                if (submitter.tagName === 'BUTTON') {
                    const spinner = document.createElement('span');
                    spinner.className = 'spinner-border spinner-border-sm';
                    spinner.setAttribute('role', 'status');
                    spinner.setAttribute('aria-hidden', 'true');
                    submitter.prepend(spinner);
                }

                setTimeout(() => {
                    submitter.disabled = true;
                }, 0);
            });
        });
    }

    function bindAccessPriceToggle(selectEl) {
        if (!selectEl || selectEl.dataset.accessBound === '1') {
            return;
        }

        const targetId = selectEl.getAttribute('data-access-type-select');
        const target = targetId ? document.getElementById(targetId) : null;
        if (!target) {
            return;
        }

        selectEl.dataset.accessBound = '1';
        const priceInput = target.querySelector('input[type="number"]');
        const sync = () => {
            const isPaid = selectEl.value === 'Paid';
            target.classList.toggle('d-none', !isPaid);
            if (priceInput) {
                priceInput.required = isPaid;
                if (!isPaid) {
                    priceInput.value = '';
                }
            }
        };

        selectEl.addEventListener('change', sync);
        sync();
    }

    function initAccessTypePriceToggles() {
        document.querySelectorAll('[data-access-type-select]').forEach(bindAccessPriceToggle);
    }

    function initBookFormatAndDynamicResources() {
        const formatSelect = document.getElementById('bookFormatSelect');
        const shelfWrap = document.getElementById('shelfLocationField');
        const copiesWrap = document.getElementById('totalCopiesField');
        const copiesInput = document.getElementById('totalCopiesInput');

        if (formatSelect && shelfWrap && copiesWrap) {
            const syncFormat = () => {
                const isDigitalOnly = formatSelect.value === 'DigitalOnly';
                shelfWrap.classList.toggle('d-none', isDigitalOnly);
                copiesWrap.classList.toggle('d-none', isDigitalOnly);
                if (copiesInput) {
                    copiesInput.required = !isDigitalOnly;
                    if (isDigitalOnly) {
                        copiesInput.value = '0';
                    } else if (copiesInput.value === '' || copiesInput.value === '0') {
                        copiesInput.value = '1';
                    }
                }
            };

            formatSelect.addEventListener('change', syncFormat);
            syncFormat();
        }

        const filesList = document.getElementById('pendingDigitalFilesList');
        const addFileBtn = document.getElementById('addPendingFileBtn');
        const linksList = document.getElementById('pendingDigitalLinksList');
        const addLinkBtn = document.getElementById('addPendingLinkBtn');

        function reindexRows(container, prefix, selector) {
            if (!container) return;
            const rows = container.querySelectorAll(selector);
            rows.forEach((row, idx) => {
                row.setAttribute('data-row-index', String(idx));
                row.querySelectorAll('[name]').forEach((el) => {
                    el.name = el.name.replace(new RegExp(`^${prefix}\\[\\d+\\]`), `${prefix}[${idx}]`);
                });
                row.querySelectorAll('[id]').forEach((el) => {
                    if (el.id.startsWith(`${prefix}_`)) {
                        el.id = el.id.replace(new RegExp(`^${prefix}_\\d+__`), `${prefix}_${idx}__`);
                    }
                    if (el.id.startsWith('pendingFilePriceGroup_') || el.id.startsWith('pendingLinkPriceGroup_')) {
                        const groupPrefix = prefix === 'NewDigitalFiles' ? 'pendingFilePriceGroup_' : 'pendingLinkPriceGroup_';
                        el.id = `${groupPrefix}${idx}`;
                    }
                });
                row.querySelectorAll('label[for]').forEach((lbl) => {
                    const f = lbl.getAttribute('for');
                    if (f && f.startsWith(`${prefix}_`)) {
                        lbl.setAttribute('for', f.replace(new RegExp(`^${prefix}_\\d+__`), `${prefix}_${idx}__`));
                    }
                });
                row.querySelectorAll('[data-access-type-select]').forEach((sel) => {
                    const groupPrefix = prefix === 'NewDigitalFiles' ? 'pendingFilePriceGroup_' : 'pendingLinkPriceGroup_';
                    sel.setAttribute('data-access-type-select', `${groupPrefix}${idx}`);
                    sel.dataset.accessBound = '';
                    bindAccessPriceToggle(sel);
                });
            });
        }

        function attachRowHandlers(container, prefix, selector) {
            if (!container) return;
            container.addEventListener('click', (e) => {
                const btn = e.target.closest('.remove-pending-row-btn');
                if (!btn) return;
                const rows = container.querySelectorAll(selector);
                const row = btn.closest(selector);
                if (!row) return;
                if (rows.length <= 1) {
                    row.querySelectorAll('input').forEach((inp) => {
                        if (inp.type === 'checkbox') inp.checked = false;
                        else inp.value = '';
                    });
                    const sel = row.querySelector('select');
                    if (sel) {
                        sel.value = 'BorrowToRead';
                        sel.dispatchEvent(new Event('change'));
                    }
                    return;
                }
                row.remove();
                reindexRows(container, prefix, selector);
            });
        }

        if (addFileBtn && filesList) {
            attachRowHandlers(filesList, 'NewDigitalFiles', '.pending-file-row');
            addFileBtn.addEventListener('click', () => {
                const template = filesList.querySelector('.pending-file-row');
                if (!template) return;
                const clone = template.cloneNode(true);
                clone.querySelectorAll('input').forEach((inp) => {
                    if (inp.type === 'checkbox') inp.checked = false;
                    else inp.value = '';
                });
                const sel = clone.querySelector('select');
                if (sel) {
                    sel.value = 'BorrowToRead';
                    sel.dataset.accessBound = '';
                }
                filesList.appendChild(clone);
                reindexRows(filesList, 'NewDigitalFiles', '.pending-file-row');
            });
        }

        if (addLinkBtn && linksList) {
            attachRowHandlers(linksList, 'NewDigitalLinks', '.pending-link-row');
            addLinkBtn.addEventListener('click', () => {
                const template = linksList.querySelector('.pending-link-row');
                if (!template) return;
                const clone = template.cloneNode(true);
                clone.querySelectorAll('input').forEach((inp) => { inp.value = ''; });
                const sel = clone.querySelector('select');
                if (sel) {
                    sel.value = 'BorrowToRead';
                    sel.dataset.accessBound = '';
                }
                linksList.appendChild(clone);
                reindexRows(linksList, 'NewDigitalLinks', '.pending-link-row');
            });
        }
    }

    document.addEventListener('DOMContentLoaded', () => {
        updateToggleUi(getCurrentTheme());
        initTopBarTooltips();

        document.querySelectorAll('[data-theme-toggle]').forEach((btn) => {
            btn.addEventListener('click', () => {
                const nextTheme = getCurrentTheme() === 'dark' ? 'light' : 'dark';
                applyTheme(nextTheme);
            });
        });

        initDesktopSidebarToggle();
        initCoverImageFallbacks();
        initFormLoadingStates();
        initAccessTypePriceToggles();
        initBookFormatAndDynamicResources();
        initNotifications();
    });
})();
