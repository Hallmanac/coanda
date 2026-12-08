import { act } from 'react';
import type { Root } from 'react-dom/client';
import { vi } from 'vitest';
import { forgetSession } from '../api/daemon';
import { boot } from '../boot';

/** The page opened at the address given, with its root and its container. */
export type OpenedPage = { readonly root: Root; readonly container: HTMLElement };

/** Puts the page at an address under /portal/, then boots it and lets the exchange and the first poll settle. */
export async function openPage(address: string): Promise<OpenedPage> {
  forgetSession();
  window.history.replaceState(null, '', address);
  document.body.replaceChildren();
  const container = document.createElement('div');
  document.body.append(container);
  let root: Root | undefined;
  await act(async () => {
    root = boot(window, container);
  });
  await settle();
  if (root === undefined) {
    throw new Error('The page did not boot.');
  }

  return { root, container };
}

/** Opens the page at an address under /portal/, then moves from the fleet home it lands on to the screen named. */
export async function openScreen(address: string, screen: 'Needs you'): Promise<OpenedPage> {
  const opened = await openPage(address);
  await click(tab(opened.container, screen));
  return opened;
}

/** The tab in the page's bar that opens the screen named. */
export function tab(within: Element, screen: 'Fleet' | 'Needs you'): HTMLButtonElement {
  const found = [...within.querySelectorAll('nav[aria-label="Screens"] button')].find((candidate) => candidate.textContent?.trim() === screen);
  if (!(found instanceof HTMLButtonElement)) {
    throw new Error(`No tab reads '${screen}'.`);
  }

  return found;
}

/** Lets every pending answer and render finish without moving the clock. */
export async function settle(): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
}

/** Moves the clock on, letting every answer and render on the way finish. */
export async function wait(milliseconds: number): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(milliseconds);
  });
}

/** Sets the tab's visibility and tells the page, as the browser does. */
export async function setVisible(visible: boolean): Promise<void> {
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (visible ? 'visible' : 'hidden') });
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => !visible });
  await act(async () => {
    document.dispatchEvent(new Event('visibilitychange'));
    await vi.advanceTimersByTimeAsync(0);
  });
}

/** Types into a field as a person does, so React's change handler sees it. */
export async function type(field: HTMLInputElement | HTMLTextAreaElement, value: string): Promise<void> {
  const prototype = field instanceof HTMLTextAreaElement
    ? HTMLTextAreaElement.prototype
    : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(prototype, 'value')?.set?.call(field, value);
    field.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

/** Clicks a button and lets the act's answer and the render after it finish. */
export async function click(button: HTMLElement): Promise<void> {
  await act(async () => {
    button.click();
    await vi.advanceTimersByTimeAsync(0);
  });
}

/** The button inside an element whose text is the text given. */
export function button(within: Element, text: string): HTMLButtonElement {
  const found = [...within.querySelectorAll('button')].find((candidate) => candidate.textContent?.trim() === text);
  if (found === undefined) {
    throw new Error(`No button reads '${text}'.`);
  }

  return found;
}

/** The field labelled with the text given. */
export function field(within: Element, label: string): HTMLInputElement | HTMLTextAreaElement {
  const found = [...within.querySelectorAll('label')].find((candidate) => candidate.textContent?.trim() === label);
  const control = found === undefined
    ? null
    : document.getElementById(found.htmlFor);
  if (!(control instanceof HTMLInputElement || control instanceof HTMLTextAreaElement)) {
    throw new Error(`No field is labelled '${label}'.`);
  }

  return control;
}
