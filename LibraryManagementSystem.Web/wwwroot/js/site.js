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

    function syncSidebarGroupBadge(groupEl) {
        if (!groupEl) {
            return;
        }

        const groupBadge = groupEl.querySelector('[data-sidebar-group-badge]');
        if (!groupBadge) {
            return;
        }

        let total = 0;
        let tone = 'primary';

        groupEl.querySelectorAll('[data-sidebar-badge]').forEach((badgeEl) => {
            const count = Number.parseInt(badgeEl.dataset.badgeCount || badgeEl.textContent || '0', 10);
            if (!Number.isFinite(count) || count <= 0) {
                return;
            }
            total += count;
            const itemTone = badgeEl.getAttribute('data-badge-tone') || 'primary';
            if (itemTone === 'danger') {
                tone = 'danger';
            } else if (tone !== 'danger' && itemTone === 'success') {
                tone = 'success';
            }
        });

        groupBadge.classList.remove('lms-nav-badge-primary', 'lms-nav-badge-success', 'lms-nav-badge-danger');
        groupBadge.classList.add(`lms-nav-badge-${tone}`);

        if (total > 0) {
            groupBadge.textContent = total > 99 ? '99+' : String(total);
            groupBadge.classList.remove('d-none');
        } else {
            groupBadge.textContent = '0';
            groupBadge.classList.add('d-none');
        }
    }

    function applySidebarBadgeValue(badgeKey, count) {
        const safeCount = Number.isFinite(count) && count > 0 ? Math.floor(count) : 0;
        document.querySelectorAll(`[data-sidebar-badge="${badgeKey}"]`).forEach((badgeEl) => {
            badgeEl.dataset.badgeCount = String(safeCount);
            const suffix = badgeEl.getAttribute('data-badge-suffix') || '';
            badgeEl.setAttribute('aria-label', suffix ? `${safeCount} ${suffix}` : String(safeCount));

            if (safeCount > 0) {
                badgeEl.textContent = safeCount > 99 ? '99+' : String(safeCount);
                badgeEl.classList.remove('d-none');
            } else {
                badgeEl.textContent = '0';
                badgeEl.classList.add('d-none');
            }

            syncSidebarGroupBadge(badgeEl.closest('.lms-sidebar-group'));
        });
    }

    function updateBadge(unreadCount) {
        const safeUnread = Number.isFinite(unreadCount) && unreadCount > 0 ? Math.floor(unreadCount) : 0;
        const badge = document.getElementById('notificationBadge');
        if (badge) {
            if (safeUnread > 0) {
                badge.textContent = safeUnread > 99 ? '99+' : String(safeUnread);
                badge.classList.remove('d-none');
            } else {
                badge.textContent = '0';
                badge.classList.add('d-none');
            }
        }

        applySidebarBadgeValue('notifications', safeUnread);
    }

    async function refreshSidebarBadgesFromServer() {
        const hasSidebarBadges = document.querySelector('[data-sidebar-badge]') !== null;
        if (!hasSidebarBadges) {
            return;
        }

        try {
            const response = await fetch('/Notifications/SidebarBadges', {
                headers: { 'X-Requested-With': 'XMLHttpRequest' },
                cache: 'no-store'
            });
            if (!response.ok) {
                return;
            }

            const data = await response.json();
            if (typeof data.unreadNotifications === 'number') {
                updateBadge(data.unreadNotifications);
            }
            if (typeof data.readyReservations === 'number') {
                applySidebarBadgeValue('ready-reservations', data.readyReservations);
            }
            if (typeof data.overdueBooks === 'number') {
                applySidebarBadgeValue('overdue-books', data.overdueBooks);
            }
        } catch {
            // Keep existing counts if network refresh fails transiently.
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
            refreshSidebarBadgesFromServer();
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

    function isDesktopViewport() {
        return window.innerWidth >= 992;
    }

    function syncSidebarPanelInertStates() {
        const shell = document.querySelector('.lms-shell');
        const railMode = Boolean(shell && shell.classList.contains('lms-sidebar-collapsed') && isDesktopViewport());

        document.querySelectorAll('#appSidebar .lms-sidebar-group-panel').forEach((panel) => {
            if (railMode) {
                panel.inert = false;
            } else {
                panel.inert = panel.getAttribute('data-open') !== 'true';
            }
        });
    }

    function syncSidebarRailTooltips() {
        const shell = document.querySelector('.lms-shell');
        const sidebar = document.getElementById('appSidebar');
        if (!shell || !sidebar || !window.bootstrap?.Tooltip) {
            return;
        }

        const enableTooltips = shell.classList.contains('lms-sidebar-collapsed') && isDesktopViewport();
        sidebar.querySelectorAll('[data-sidebar-tooltip]').forEach((el) => {
            const label = el.getAttribute('data-sidebar-tooltip') || '';
            const existing = window.bootstrap.Tooltip.getInstance(el);

            if (enableTooltips && label) {
                el.setAttribute('data-bs-title', label);
                if (!existing) {
                    window.bootstrap.Tooltip.getOrCreateInstance(el, {
                        title: label,
                        placement: 'right',
                        trigger: 'hover focus',
                        container: 'body'
                    });
                }
            } else {
                if (existing) {
                    existing.dispose();
                }
                el.removeAttribute('data-bs-title');
            }
        });
    }

    function initDesktopSidebarToggle() {
        const shell = document.querySelector('.lms-shell');
        const toggleButtons = document.querySelectorAll('[data-sidebar-collapse]');
        if (!shell || toggleButtons.length === 0) {
            return;
        }

        const SIDEBAR_KEY = 'lms-sidebar-collapsed';

        const syncButtons = (collapsed) => {
            const label = collapsed ? 'Expand sidebar' : 'Collapse sidebar';
            toggleButtons.forEach((btn) => {
                btn.setAttribute('aria-expanded', String(!collapsed));
                btn.setAttribute('aria-label', label);
                if (btn.hasAttribute('data-sidebar-tooltip')) {
                    btn.setAttribute('data-sidebar-tooltip', label);
                }
            });
        };

        try {
            if (localStorage.getItem(SIDEBAR_KEY) === '1') {
                shell.classList.add('lms-sidebar-collapsed');
            }
        } catch {
            // Ignore storage errors in restricted browsing modes.
        }

        syncButtons(shell.classList.contains('lms-sidebar-collapsed'));
        syncSidebarPanelInertStates();
        syncSidebarRailTooltips();

        toggleButtons.forEach((btn) => {
            btn.addEventListener('click', () => {
                const collapsed = shell.classList.toggle('lms-sidebar-collapsed');
                syncButtons(collapsed);
                syncSidebarPanelInertStates();
                syncSidebarRailTooltips();
                try {
                    localStorage.setItem(SIDEBAR_KEY, collapsed ? '1' : '0');
                } catch {
                    // Ignore storage errors.
                }
            });
        });

        let lastDesktop = isDesktopViewport();
        window.addEventListener('resize', () => {
            const nowDesktop = isDesktopViewport();
            if (nowDesktop !== lastDesktop) {
                lastDesktop = nowDesktop;
                syncSidebarPanelInertStates();
                syncSidebarRailTooltips();
            }
        });
    }

    function initSidebarGroupsAndKeyboardNav() {
        const sidebar = document.getElementById('appSidebar');
        const nav = sidebar?.querySelector('[data-sidebar-nav]');
        if (!sidebar || !nav) {
            return;
        }

        const roleKey = sidebar.getAttribute('data-role-key') || 'guest';
        const STORAGE_KEY = `lms-sidebar-groups:${roleKey}`;

        const loadState = () => {
            try {
                const raw = localStorage.getItem(STORAGE_KEY);
                return raw ? JSON.parse(raw) : {};
            } catch {
                return {};
            }
        };

        const saveState = (state) => {
            try {
                localStorage.setItem(STORAGE_KEY, JSON.stringify(state));
            } catch {
                // Ignore storage errors.
            }
        };

        const savedState = loadState();

        const setGroupOpen = (groupEl, open, persist) => {
            const groupKey = groupEl.getAttribute('data-sidebar-group');
            const toggle = groupEl.querySelector('[data-sidebar-group-toggle]');
            const panel = groupEl.querySelector('.lms-sidebar-group-panel');
            if (!toggle || !panel) {
                return;
            }

            toggle.setAttribute('aria-expanded', String(open));
            panel.setAttribute('data-open', String(open));
            syncSidebarPanelInertStates();
            syncSidebarGroupBadge(groupEl);

            if (persist && groupKey) {
                savedState[groupKey] = open;
                saveState(savedState);
            }
        };

        sidebar.querySelectorAll('.lms-sidebar-group').forEach((groupEl) => {
            const groupKey = groupEl.getAttribute('data-sidebar-group');
            const containsActive = groupEl.getAttribute('data-contains-active') === 'true';

            if (containsActive) {
                setGroupOpen(groupEl, true, false);
            } else if (groupKey && Object.prototype.hasOwnProperty.call(savedState, groupKey)) {
                setGroupOpen(groupEl, Boolean(savedState[groupKey]), false);
            } else {
                syncSidebarGroupBadge(groupEl);
            }

            const toggle = groupEl.querySelector('[data-sidebar-group-toggle]');
            if (toggle) {
                toggle.addEventListener('click', () => {
                    const isCurrentlyOpen = toggle.getAttribute('aria-expanded') === 'true';
                    setGroupOpen(groupEl, !isCurrentlyOpen, true);
                });
            }
        });

        const getNavFocusableItems = () => {
            const shell = document.querySelector('.lms-shell');
            const railMode = Boolean(shell && shell.classList.contains('lms-sidebar-collapsed') && isDesktopViewport());
            const candidates = Array.from(nav.querySelectorAll('[data-sidebar-group-toggle], .lms-nav-link'));
            return candidates.filter((el) => {
                if (railMode && el.matches('[data-sidebar-group-toggle]')) {
                    return false;
                }
                const panel = el.closest('.lms-sidebar-group-panel');
                if (panel && !railMode && panel.getAttribute('data-open') !== 'true') {
                    return false;
                }
                return el.offsetParent !== null;
            });
        };

        nav.addEventListener('keydown', (e) => {
            const activeEl = document.activeElement;
            if (!activeEl || !nav.contains(activeEl)) {
                return;
            }

            if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'Home' || e.key === 'End') {
                const items = getNavFocusableItems();
                if (items.length === 0) {
                    return;
                }

                e.preventDefault();
                const currentIndex = items.indexOf(activeEl);
                if (e.key === 'Home') {
                    items[0].focus();
                } else if (e.key === 'End') {
                    items[items.length - 1].focus();
                } else if (e.key === 'ArrowDown') {
                    const next = currentIndex >= 0 ? (currentIndex + 1) % items.length : 0;
                    items[next].focus();
                } else {
                    const prev = currentIndex >= 0 ? (currentIndex - 1 + items.length) % items.length : items.length - 1;
                    items[prev].focus();
                }
                return;
            }

            if (activeEl.matches('[data-sidebar-group-toggle]')) {
                const groupEl = activeEl.closest('.lms-sidebar-group');
                if (!groupEl) {
                    return;
                }
                const isOpen = activeEl.getAttribute('aria-expanded') === 'true';

                if (e.key === 'ArrowRight') {
                    e.preventDefault();
                    if (!isOpen) {
                        setGroupOpen(groupEl, true, true);
                    } else {
                        const firstLink = groupEl.querySelector('.lms-nav-link');
                        firstLink?.focus();
                    }
                } else if (e.key === 'ArrowLeft' && isOpen) {
                    e.preventDefault();
                    setGroupOpen(groupEl, false, true);
                }
                return;
            }

            if (activeEl.matches('.lms-nav-link') && e.key === 'ArrowLeft') {
                const groupEl = activeEl.closest('.lms-sidebar-group');
                const toggle = groupEl?.querySelector('[data-sidebar-group-toggle]');
                if (toggle && toggle.offsetParent !== null) {
                    e.preventDefault();
                    toggle.focus();
                }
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

    function initCatalogFilterToolbar() {
        const form = document.getElementById('catalogFilterForm');
        if (!form) {
            return;
        }

        const topbar = document.querySelector('.lms-topbar');
        const syncTopbarOffset = () => {
            if (topbar) {
                const h = Math.ceil(topbar.getBoundingClientRect().height);
                document.documentElement.style.setProperty('--lms-topbar-offset', `${h}px`);
            }
        };
        syncTopbarOffset();
        window.addEventListener('resize', syncTopbarOffset);

        const queryInput = document.getElementById('catalogQuery');
        const clearBtn = document.getElementById('catalogSearchClearBtn');
        const categoryInput = document.getElementById('catalogSelectedCategory');
        const sortSelect = document.getElementById('catalogSortBy');
        const archivedCheck = document.getElementById('includeArchived');
        const mobileSort = document.querySelector('[data-mobile-sort]');
        const mobileArchived = document.querySelector('[data-mobile-archived]');
        const mobileBadge = document.getElementById('catalogMobileFilterBadge');

        let activeAbort = null;
        let debounceTimer = null;

        function updateClearBtnVisibility() {
            if (!clearBtn || !queryInput) return;
            clearBtn.classList.toggle('d-none', queryInput.value.trim().length === 0);
        }

        function updateMobileControlsFromForm() {
            const checkedAvail = form.querySelector('input[name="availability"]:checked');
            const availVal = checkedAvail ? checkedAvail.value : '';
            document.querySelectorAll('[data-mobile-availability]').forEach((radio) => {
                radio.checked = radio.value === availVal;
            });

            if (mobileSort && sortSelect) {
                mobileSort.value = sortSelect.value;
            }
            if (mobileArchived && archivedCheck) {
                mobileArchived.checked = archivedCheck.checked;
            }

            if (mobileBadge) {
                let count = 0;
                if (availVal) count++;
                if (sortSelect && sortSelect.value !== 'TitleAsc') count++;
                if (archivedCheck && archivedCheck.checked) count++;
                mobileBadge.textContent = String(count);
                mobileBadge.classList.toggle('d-none', count === 0);
            }
        }

        function buildCatalogUrl(resetPage = true) {
            const action = form.getAttribute('action') || '/Books';
            const params = new URLSearchParams();
            const q = queryInput ? queryInput.value.trim() : '';
            const cat = categoryInput ? categoryInput.value.trim() : '';
            const availEl = form.querySelector('input[name="availability"]:checked');
            const avail = availEl ? availEl.value : '';
            const sort = sortSelect ? sortSelect.value : '';
            const archived = archivedCheck ? archivedCheck.checked : false;

            if (q) params.set('query', q);
            if (cat) params.set('category', cat);
            if (avail) params.set('availability', avail);
            if (sort && sort !== 'TitleAsc') params.set('sortBy', sort);
            if (archived) params.set('includeArchived', 'true');
            if (!resetPage) {
                const currentParams = new URLSearchParams(window.location.search);
                const page = currentParams.get('page');
                if (page) params.set('page', page);
            }

            const qs = params.toString();
            return qs ? `${action}?${qs}` : action;
        }

        function syncFormFromUrl(targetUrl) {
            const parsed = new URL(targetUrl, window.location.origin);
            const p = parsed.searchParams;

            if (queryInput) queryInput.value = p.get('query') || '';
            if (categoryInput) categoryInput.value = p.get('category') || '';

            const avail = p.get('availability') || '';
            form.querySelectorAll('input[name="availability"]').forEach((r) => {
                r.checked = r.value.toLowerCase() === avail.toLowerCase();
            });

            if (sortSelect) {
                sortSelect.value = p.get('sortBy') || 'TitleAsc';
            }

            if (archivedCheck) {
                archivedCheck.checked = (p.get('includeArchived') || '').toLowerCase() === 'true';
            }

            updateClearBtnVisibility();
            updateMobileControlsFromForm();
        }

        async function loadCatalogUrl(targetUrl, pushHistory = true) {
            if (activeAbort) {
                activeAbort.abort();
            }
            activeAbort = new AbortController();

            const resultsEl = document.getElementById('catalogResultsRegion');
            if (resultsEl) {
                resultsEl.classList.add('lms-catalog-loading');
                resultsEl.setAttribute('aria-busy', 'true');
            }

            try {
                const response = await fetch(targetUrl, {
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    credentials: 'same-origin',
                    signal: activeAbort.signal
                });

                if (!response.ok) {
                    window.location.assign(targetUrl);
                    return;
                }

                const html = await response.text();
                const doc = new DOMParser().parseFromString(html, 'text/html');
                const nextResults = doc.getElementById('catalogResultsRegion');
                const nextChips = doc.getElementById('catalogChipsContainer');
                const curChips = document.getElementById('catalogChipsContainer');

                if (!nextResults || !resultsEl) {
                    window.location.assign(targetUrl);
                    return;
                }

                resultsEl.innerHTML = nextResults.innerHTML;
                resultsEl.classList.remove('lms-catalog-loading');
                resultsEl.removeAttribute('aria-busy');

                if (nextChips && curChips) {
                    curChips.innerHTML = nextChips.innerHTML;
                    scrollActiveChipIntoView();
                }

                if (pushHistory) {
                    window.history.pushState({ catalogUrl: targetUrl }, '', targetUrl);
                }

                initCoverImageFallbacks();
            } catch (err) {
                if (err && err.name === 'AbortError') {
                    return;
                }
                window.location.assign(targetUrl);
            }
        }

        function scrollActiveChipIntoView() {
            const activeChip = document.querySelector('.lms-category-chips-scroll .lms-category-chip.active');
            if (activeChip && typeof activeChip.scrollIntoView === 'function') {
                activeChip.scrollIntoView({ behavior: 'smooth', inline: 'nearest', block: 'nearest' });
            }
        }

        function applyFormFiltersNow() {
            updateMobileControlsFromForm();
            const url = buildCatalogUrl(true);
            loadCatalogUrl(url, true);
        }

        if (queryInput) {
            queryInput.addEventListener('input', () => {
                updateClearBtnVisibility();
                clearTimeout(debounceTimer);
                debounceTimer = setTimeout(applyFormFiltersNow, 320);
            });
        }

        if (clearBtn && queryInput) {
            clearBtn.addEventListener('click', () => {
                clearTimeout(debounceTimer);
                queryInput.value = '';
                updateClearBtnVisibility();
                queryInput.focus();
                applyFormFiltersNow();
            });
        }

        form.addEventListener('submit', (e) => {
            e.preventDefault();
            clearTimeout(debounceTimer);
            applyFormFiltersNow();
        });

        form.querySelectorAll('input[name="availability"]').forEach((radio) => {
            radio.addEventListener('change', applyFormFiltersNow);
        });

        if (sortSelect) {
            sortSelect.addEventListener('change', applyFormFiltersNow);
        }

        if (archivedCheck) {
            archivedCheck.addEventListener('change', applyFormFiltersNow);
        }

        // Mobile offcanvas controls mirror into canonical form controls
        document.querySelectorAll('[data-mobile-availability]').forEach((radio) => {
            radio.addEventListener('change', () => {
                const target = form.querySelector(`input[name="availability"][value="${radio.value}"]`);
                if (target) {
                    target.checked = true;
                    applyFormFiltersNow();
                }
            });
        });

        if (mobileSort && sortSelect) {
            mobileSort.addEventListener('change', () => {
                sortSelect.value = mobileSort.value;
                applyFormFiltersNow();
            });
        }

        if (mobileArchived && archivedCheck) {
            mobileArchived.addEventListener('change', () => {
                archivedCheck.checked = mobileArchived.checked;
                applyFormFiltersNow();
            });
        }

        // Intercept category chips, active filter tags, Clear all, and pagination links smoothly
        document.addEventListener('click', (e) => {
            const link = e.target.closest('a[data-catalog-chip], a[data-catalog-link]');
            if (!link || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) {
                return;
            }

            const li = link.closest('.page-item');
            if (li && li.classList.contains('disabled')) {
                e.preventDefault();
                return;
            }

            e.preventDefault();
            const href = link.getAttribute('href');
            if (!href) return;

            syncFormFromUrl(href);
            loadCatalogUrl(href, true);
        });

        window.addEventListener('popstate', () => {
            const currentUrl = window.location.pathname + window.location.search;
            syncFormFromUrl(currentUrl);
            loadCatalogUrl(currentUrl, false);
        });

        updateClearBtnVisibility();
        updateMobileControlsFromForm();
        scrollActiveChipIntoView();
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

        initSidebarGroupsAndKeyboardNav();
        initDesktopSidebarToggle();
        initCoverImageFallbacks();
        initFormLoadingStates();
        initAccessTypePriceToggles();
        initBookFormatAndDynamicResources();
        initCatalogFilterToolbar();
        initNotifications();
    });
})();
