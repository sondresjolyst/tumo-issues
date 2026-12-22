import { useEffect, useRef, type RefObject } from 'react';
import { holdsReplyDraft } from './useEscapeClose';

/** Controls keep their own job. A click on a card or row opens that issue instead, a filter changes the list. */
const CONTROL =
    'a[href], button, input, select, textarea, label, summary, [contenteditable="true"], ' +
    '[role="button"], [role="link"], [role="checkbox"], [role="switch"], [role="menuitem"], [role="option"], [role="tab"]';
/** A popover that closes itself on a click outside. That click is spent on the popover. */
const OPEN_POPOVER = '[aria-expanded="true"][aria-controls]';
/** The pointer moves this far before dnd-kit starts a drag, so a longer move is a drag or a selection. */
const MOVE_PX = 5;

/** True when the pointer is on the element's own scrollbar, as on the board's lane row. */
function onScrollbar(el: Element, e: PointerEvent): boolean {
    const scrolls = el.scrollWidth > el.clientWidth || el.scrollHeight > el.clientHeight;
    if (!scrolls || el.clientWidth === 0) return false;
    const box = el.getBoundingClientRect();
    return e.clientX - box.left - el.clientLeft >= el.clientWidth || e.clientY - box.top - el.clientTop >= el.clientHeight;
}

/**
 * Calls `close` on a primary click in the page's main area outside the panel, while `active`. Controls, drags,
 * selections that start in the panel and clicks outside main, such as toasts and portals, keep it open. A reply
 * being written keeps it open too, as with Escape.
 */
export function useOutsideClose(active: boolean, panelRef: RefObject<HTMLElement | null>, close: () => void): void {
    const closeRef = useRef(close);
    useEffect(() => {
        closeRef.current = close;
    }, [close]);
    // Where a press that may close the panel started. A render between press and click keeps it.
    const start = useRef<{ x: number; y: number } | null>(null);

    useEffect(() => {
        if (!active) return;
        const onDown = (e: PointerEvent) => {
            start.current = null;
            const panel = panelRef.current;
            const target = e.target;
            if (!e.isPrimary || e.button !== 0 || !panel || !(target instanceof Element)) return;
            if (panel.contains(target) || !target.closest('main') || target.closest(CONTROL) || onScrollbar(target, e)) return;
            // Read before the press moves focus away from the reply box or closes a popover.
            if (document.querySelector(OPEN_POPOVER) || holdsReplyDraft(document.activeElement)) return;
            start.current = { x: e.clientX, y: e.clientY };
        };
        const onCancel = () => {
            start.current = null;
        };
        const onClick = (e: MouseEvent) => {
            const from = start.current;
            start.current = null;
            // A click from the keyboard has no press behind it.
            if (!from || e.defaultPrevented || e.button !== 0 || e.detail === 0) return;
            if (Math.hypot(e.clientX - from.x, e.clientY - from.y) > MOVE_PX) return;
            closeRef.current();
        };
        document.addEventListener('pointerdown', onDown, true);
        document.addEventListener('pointercancel', onCancel, true);
        document.addEventListener('click', onClick);
        return () => {
            document.removeEventListener('pointerdown', onDown, true);
            document.removeEventListener('pointercancel', onCancel, true);
            document.removeEventListener('click', onClick);
        };
    }, [active, panelRef]);
}
