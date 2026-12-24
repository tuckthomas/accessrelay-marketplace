import { React, useEffect, useRef, useState } from './host.js';

/** Dragging with pointer events: Studio's window does not pass on the browser's own drag and drop.
 * A drop target is any element with data-drop. Touch keeps scrolling, and uses the clicks every card also supports. */
export function useMoveDrag<T>(onDrop: (item: T, target: string) => void) {
  const [drag, setDrag] = useState<{ label: string; over: string } | null>(null);
  const ghost = useRef<HTMLDivElement | null>(null);
  const drop = useRef(onDrop);
  const cancel = useRef<(() => void) | null>(null);
  drop.current = onDrop;
  useEffect(() => () => cancel.current?.(), []);

  function grab(item: T, label: string) {
    return (event: { button: number; pointerType: string; clientX: number; clientY: number; currentTarget: HTMLElement }) => {
      if (event.button !== 0 || event.pointerType === 'touch') return;
      cancel.current?.();
      const start = event;
      let page = event.currentTarget.parentElement;
      while (page && !(page.scrollHeight > page.clientHeight && /auto|scroll/.test(getComputedStyle(page).overflowY))) page = page.parentElement;
      page ??= document.documentElement;
      let moving = false, at = { x: start.clientX, y: start.clientY };
      const under = () => document.elementFromPoint?.(at.x, at.y)?.closest('[data-drop]')?.getAttribute('data-drop') ?? '';
      const follow = () => { if (ghost.current) ghost.current.style.transform = `translate(${at.x + 12}px, ${at.y + 12}px)`; };
      const move = (next: PointerEvent) => {
        if (next.buttons === 0) { stop(); return; }
        at = { x: next.clientX, y: next.clientY };
        if (!moving && Math.hypot(at.x - start.clientX, at.y - start.clientY) < 6) return;
        moving = true;
        const over = under();
        setDrag(old => old?.over === over ? old : { label, over });
        follow(); requestAnimationFrame(follow);
        if (!scrolling) scrolling = requestAnimationFrame(scroll);
      };
      // Holding a move near the top or bottom scrolls the page, so every button can be reached.
      let scrolling = 0;
      const scroll = () => {
        const speed = at.y < 70 ? -12 : at.y > window.innerHeight - 70 ? 12 : 0;
        scrolling = speed ? requestAnimationFrame(scroll) : 0;
        if (speed) page?.scrollBy(0, speed);
      };
      const up = (next: PointerEvent) => {
        at = { x: next.clientX, y: next.clientY };
        const target = moving ? under() : '';
        if (moving) {
          // The click that ends a drag must not also pick the card up.
          const swallow = (click: Event) => { click.stopPropagation(); click.preventDefault(); };
          window.addEventListener('click', swallow, { capture: true, once: true });
          setTimeout(() => window.removeEventListener('click', swallow, true), 0);
        }
        stop();
        if (target) drop.current(item, target);
      };
      const key = (next: KeyboardEvent) => { if (next.key === 'Escape' && moving) { next.preventDefault(); next.stopPropagation(); stop(); } };
      const stop = () => {
        window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up);
        window.removeEventListener('pointercancel', stop); window.removeEventListener('blur', stop);
        window.removeEventListener('keydown', key, true);
        cancelAnimationFrame(scrolling); cancel.current = null; setDrag(null);
      };
      cancel.current = stop;
      window.addEventListener('pointermove', move); window.addEventListener('pointerup', up);
      window.addEventListener('pointercancel', stop); window.addEventListener('blur', stop);
      window.addEventListener('keydown', key, true);
    };
  }

  return { grab, over: drag?.over ?? '', dragging: !!drag, ghost: drag && <div ref={ghost} className="dribble-ghost" aria-hidden="true">{drag.label}</div> };
}
