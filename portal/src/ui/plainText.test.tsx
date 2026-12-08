import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionGranted, answer, fakeDaemon, flowRunView, heldFollowView, heldParcelView, nodeView, pausedView, projectView, statusView, stepView } from '../test/fakeDaemon';
import { plain } from '../plain';
import { button, click, openPage, openScreen, setVisible, type OpenedPage } from '../test/page';

// Text another author wrote, built to become markup, a link, or a script if the page ever read it as anything but text.
const Hostile = [
  '<script>alert("script")</script>',
  '<img src=x onerror="alert(\'image\')">',
  '[a markdown link](https://example.com/)',
  'javascript:alert("address")',
];

const Written = Hostile.join(' then ');

// Every bidirectional control the page must never draw: U+061C, U+200E, U+200F, U+202A to U+202E, and U+2066 to U+2069.
const Controls = [
  '\u061C',
  '\u200E',
  '\u200F',
  '\u202A',
  '\u202B',
  '\u202C',
  '\u202D',
  '\u202E',
  '\u2066',
  '\u2067',
  '\u2068',
  '\u2069',
];

// The characters that draw nothing yet change what text says: the zero-width space, word joiner, and byte order mark,
// and the first, a letter's, and the last of the tag characters.
const Invisible = ['\u200B', '\u2060', '\uFEFF', '\u{E0000}', '\u{E0041}', '\u{E007F}'];

describe('plain', () => {
  it('marks every bidirectional control, zero-width character, and tag character by its code point and leaves other text as it is', () => {
    expect(plain(`a${Controls.join('')}b`)).toBe('a[U+061C][U+200E][U+200F][U+202A][U+202B][U+202C][U+202D][U+202E][U+2066][U+2067][U+2068][U+2069]b');
    expect(plain(`a${Invisible.join('')}b`)).toBe('a[U+200B][U+2060][U+FEFF][U+E0000][U+E0041][U+E007F]b');
    expect(plain('Plain text, with \u00e9 and \u{1F600}, stays.\nSo does a line break.')).toBe('Plain text, with \u00e9 and \u{1F600}, stays.\nSo does a line break.');
    expect(plain('\u{E0080}')).toBe('\u{E0080}');
  });
});

describe('text another author wrote', () => {
  let page: OpenedPage | undefined;

  beforeEach(async () => {
    vi.useFakeTimers();
    await setVisible(true);
  });

  afterEach(() => {
    if (page !== undefined) {
      const opened = page;
      act(() => opened.root.unmount());
      page = undefined;
    }

    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('is drawn as literal text in a paused entry and a held entry, and never as a link, an image, or a script', async () => {
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, [pausedView({ parcelTitle: Written, reason: Written, lever: Written })]),
      'GET /attention/held': answer(200, [
        heldParcelView({ parcelTitle: Written, parcel: { ...heldParcelView()['parcel'] as object, reason: Written, lever: Written } }),
        heldFollowView({ parcelTitle: Written, follow: { ...heldFollowView()['follow'] as object, failure: Written, retry: Written } }),
      ]),
    });

    page = await openScreen('/portal/#code=c0de', 'Needs you');

    const shown = [...page.container.querySelectorAll('article')];
    expect(shown.map((entry) => entry.getAttribute('aria-label'))).toEqual(['Paused flow run', 'Held parcel', 'Held follow']);
    for (const entry of shown) {
      const values = [...entry.querySelectorAll('dd')].map((dd) => dd.textContent);
      expect(values.filter((value) => value === Written).length).toBe(3);
      for (const hostile of Hostile) {
        expect(entry.textContent).toContain(hostile);
      }

      expect(entry.querySelectorAll('a, img, script, iframe, object, embed')).toHaveLength(0);
    }

    expect(page.container.querySelectorAll('a, img, script')).toHaveLength(0);
    expect(document.querySelectorAll('script')).toHaveLength(0);
  });

  it('never draws a bidirectional control from a parcel title, and marks where each was', async () => {
    const title = `Release ${Controls.join('x')} notes`;
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /attention': answer(200, [pausedView({ parcelTitle: title })]),
      'GET /attention/held': answer(200, [heldParcelView({ parcelTitle: title })]),
    });

    page = await openScreen('/portal/#code=c0de', 'Needs you');

    const text = page.container.textContent ?? '';
    expect(text).toContain('Release ');
    for (const control of Controls) {
      expect(text).not.toContain(control);
    }

    expect(text).toContain('[U+202E]');
    expect(text).toContain('[U+061C]');
  });

  it('is drawn as literal text in a flow run\'s pause reason and a step\'s answer, and never as a link, an image, or a script', async () => {
    const answered = { summary: Written, links: Hostile };
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /status': answer(200, statusView()),
      'GET /node': answer(200, nodeView()),
      'GET /projects': answer(200, [projectView()]),
      'GET /attention': answer(200, []),
      'GET /attention/held': answer(200, []),
      'GET /projects/coanda': answer(200, projectView()),
      'GET /flow-runs?project=coanda': answer(200, [flowRunView({
        status: 'paused',
        pauseReason: Written,
        lever: Written,
        steps: [stepView({ answer: answered, resumeAnswer: Written })],
      })]),
    });

    page = await openPage('/portal/#code=c0de');
    await click(button(page.container, 'Open project'));
    await click(button(page.container, 'Open flow run'));

    const view = page.container.querySelector('section[aria-label="Flow run view"]') as HTMLElement;
    const reason = [...view.querySelectorAll('.fact')].find((fact) => fact.querySelector('dt')?.textContent === 'Pause reason')?.querySelector('dd');
    expect(reason?.textContent).toBe(Written);
    expect(reason?.childElementCount).toBe(0);
    const shown = view.querySelector('pre');
    expect(shown?.textContent).toBe(JSON.stringify(answered, null, 2));
    expect(shown?.childElementCount).toBe(0);
    for (const hostile of Hostile) {
      expect(view.textContent).toContain(hostile);
    }

    expect(page.container.querySelectorAll('a, img, script, iframe, object, embed')).toHaveLength(0);
    expect(shown?.closest('[data-authored]')).not.toBeNull();
    expect(reason?.closest('[data-authored]')).not.toBeNull();
  });

  it('never draws a bidirectional control from a project name, a pause reason, or a step answer', async () => {
    const written = `Release ${Controls.join('x')} notes`;
    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /status': answer(200, statusView()),
      'GET /node': answer(200, nodeView()),
      'GET /projects': answer(200, [projectView({ name: written })]),
      'GET /attention': answer(200, []),
      'GET /attention/held': answer(200, []),
    });

    page = await openPage('/portal/#code=c0de');
    const home = page.container.textContent ?? '';
    for (const control of Controls) {
      expect(home).not.toContain(control);
    }

    expect(home).toContain('[U+202E]');

    fakeDaemon({
      'POST /portal-sessions': SessionGranted,
      'GET /status': answer(200, statusView()),
      'GET /node': answer(200, nodeView()),
      'GET /projects': answer(200, [projectView()]),
      'GET /attention': answer(200, []),
      'GET /attention/held': answer(200, []),
      'GET /projects/coanda': answer(200, projectView()),
      'GET /flow-runs?project=coanda': answer(200, [flowRunView({ status: 'paused', pauseReason: written, steps: [stepView({ answer: { summary: written } })] })]),
    });
    const opened = page;
    act(() => opened.root.unmount());
    page = await openPage('/portal/#code=c0de');
    await click(button(page.container, 'Open project'));
    await click(button(page.container, 'Open flow run'));

    const text = page.container.textContent ?? '';
    for (const control of Controls) {
      expect(text).not.toContain(control);
    }

    expect(text).toContain('[U+2066]');
  });
});
