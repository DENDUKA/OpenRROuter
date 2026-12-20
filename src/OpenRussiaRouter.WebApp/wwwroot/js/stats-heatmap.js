(function () {
    'use strict';

    function init() {
        var grid = document.getElementById('st-hm-grid');
        var tooltip = document.getElementById('st-hm-tooltip');
        var periodSelect = document.getElementById('st-period-select');

        // Период — обычный GET-формой (без JS-роутинга): select отправляет её при смене.
        if (periodSelect && periodSelect.form) {
            periodSelect.addEventListener('change', function () {
                periodSelect.form.submit();
            });
        }

        if (!grid || !tooltip) return;

        function templateFor(cell) {
            var index = cell.dataset.dayIndex;
            return index === undefined ? null : document.getElementById('st-day-tpl-' + index);
        }

        function showTooltip(cell) {
            var template = templateFor(cell);
            if (!template) return;

            while (tooltip.firstChild) tooltip.removeChild(tooltip.firstChild);
            tooltip.appendChild(template.content.cloneNode(true));
            tooltip.hidden = false;

            var rect = cell.getBoundingClientRect();
            var tw = tooltip.offsetWidth;
            var th = tooltip.offsetHeight;
            var margin = 8;
            var left = rect.left + rect.width / 2 - tw / 2;
            left = Math.max(margin, Math.min(left, window.innerWidth - tw - margin));
            var top = rect.top - th - 10;
            if (top < margin) {
                top = rect.bottom + 10;
                if (top + th > window.innerHeight - margin) {
                    top = Math.max(margin, window.innerHeight - th - margin);
                }
            }
            tooltip.style.left = Math.round(left) + 'px';
            tooltip.style.top = Math.round(top) + 'px';
        }

        function hideTooltip() {
            tooltip.hidden = true;
        }

        var cells = grid.querySelectorAll('.st-hm-cell[data-day-index]');
        for (var i = 0; i < cells.length; i++) {
            (function (cell) {
                // Наведение — только для мыши/пера: touch-тап браузеры сопровождают
                // совместимыми mouseenter/mouseleave, и mouseleave сразу после тапа
                // скрывал бы тултип. Касание открывает тултип через focus/click.
                if (window.PointerEvent) {
                    cell.addEventListener('pointerenter', function (e) {
                        if (e.pointerType === 'touch') return;
                        showTooltip(cell);
                    });
                    cell.addEventListener('pointerleave', function (e) {
                        if (e.pointerType === 'touch') return;
                        hideTooltip();
                    });
                } else {
                    cell.addEventListener('mouseenter', function () { showTooltip(cell); });
                    cell.addEventListener('mouseleave', hideTooltip);
                }
                cell.addEventListener('focus', function () { showTooltip(cell); });
                cell.addEventListener('blur', hideTooltip);
                cell.addEventListener('click', function (e) {
                    e.stopPropagation();
                    showTooltip(cell);
                });
            })(cells[i]);
        }

        document.addEventListener('click', function (e) {
            if (!e.target || !e.target.closest || !e.target.closest('.st-hm-cell[data-day-index]')) {
                hideTooltip();
            }
        });
        document.addEventListener('keydown', function (e) {
            if (e.key === 'Escape') hideTooltip();
        });
        window.addEventListener('scroll', hideTooltip, { passive: true });
        window.addEventListener('resize', hideTooltip);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
