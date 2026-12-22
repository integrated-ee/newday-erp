/**
 * jsdom has no layout: every element is `content` px wide in a place of `box` px, and the boxes around tables scroll, as on
 * a phone (#955). Call it again for other sizes; `vi.restoreAllMocks()` and `stopScrolling()` undo it.
 */
export function givenSizes({ content, box }: { content: number; box: number }) {
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(content);
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(box);
}

const style = () => document.head.querySelector('style[data-scrolling]');

export function givenScrolling(selector = '.grid-scroll, .table-scroll') {
  stopScrolling();
  const element = document.createElement('style');
  element.dataset.scrolling = '';
  element.textContent = `${selector} { overflow-x: auto; overflow-y: auto; }`;
  document.head.append(element);
}

export const stopScrolling = () => style()?.remove();
