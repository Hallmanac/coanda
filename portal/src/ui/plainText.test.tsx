import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  SessionGranted,
  answer,
  fakeDaemon,
  flowRunView,
  heldFollowView,
  heldParcelView,
  nodeView,
  parcelView,
  pausedView,
  projectView,
  statusView,
  stepView,
  typeView,
  type Routes,
} from '../test/fakeDaemon';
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

// The first and last code point of each range plain() marks, as [first, last].
const Ranges: readonly (readonly [number, number])[] = [
  [0x0000, 0x0008],
  [0x000b, 0x000c],
  [0x000e, 0x001f],
  [0x007f, 0x009f],
  [0x00ad, 0x00ad],
  [0x034f, 0x034f],
  [0x061c, 0x061c],
  [0x115f, 0x1160],
  [0x17b4, 0x17b5],
  [0x180b, 0x180f],
  [0x200b, 0x200b],
  [0x200e, 0x200f],
  [0x2028, 0x2029],
  [0x202a, 0x202e],
  [0x2060, 0x206f],
  [0x3164, 0x3164],
  [0xfe00, 0xfe0d],
  [0xfeff, 0xfeff],
  [0xffa0, 0xffa0],
  [0xfff0, 0xfff8],
  [0xfff9, 0xfffb],
  [0x1bca0, 0x1bca3],
  [0x1d173, 0x1d17a],
  [0xe0000, 0xe0fff],
];

/** The mark plain() writes for a code point. */
const mark = (point: number) => `[U+${point.toString(16).toUpperCase().padStart(4, '0')}]`;

describe('plain', () => {
  it('marks every bidirectional control, zero-width character, and tag character by its code point and leaves other text as it is', () => {
    expect(plain(`a${Controls.join('')}b`)).toBe('a[U+061C][U+200E][U+200F][U+202A][U+202B][U+202C][U+202D][U+202E][U+2066][U+2067][U+2068][U+2069]b');
    expect(plain(`a${Invisible.join('')}b`)).toBe('a[U+200B][U+2060][U+FEFF][U+E0000][U+E0041][U+E007F]b');
    expect(plain('Plain text, with \u00e9 and \u{1F600}, stays.\nSo does a line break.')).toBe('Plain text, with \u00e9 and \u{1F600}, stays.\nSo does a line break.');
    expect(plain('\u{E0080}')).toBe('[U+E0080]');
  });

  it('marks the first and last character of every range it names', () => {
    for (const [first, last] of Ranges) {
      for (const point of [first, last]) {
        expect(plain(`a${String.fromCodePoint(point)}b`)).toBe(`a${mark(point)}b`);
      }
    }
  });

  it('marks nothing just outside a range it names but a neighbouring range', () => {
    const marked = (point: number) => Ranges.some(([first, last]) => point >= first && point <= last);
    for (const [first, last] of Ranges) {
      for (const point of [first - 1, last + 1]) {
        if (point === 0x000d || point < 0 || marked(point)) {
          continue;
        }

        const character = String.fromCodePoint(point);
        expect(plain(character)).toBe(character);
      }
    }
  });

  it('leaves alone the joiners and presentation selectors, a tab, a line feed, and a carriage return a line feed follows', () => {
    const kept = 'a\u200Cb\u200Dc\u{1F469}\u200D\u{1F4BB}\u2764\uFE0E\u2764\uFE0F\td\ne\r\nf';
    expect(plain(kept)).toBe(kept);
  });

  it('marks a carriage return no line feed directly follows', () => {
    expect(plain('a\rb')).toBe('a[U+000D]b');
    expect(plain('a\r')).toBe('a[U+000D]');
    expect(plain('a\r\rb\n')).toBe('a[U+000D][U+000D]b\n');
    expect(plain('a\r\r\nb')).toBe('a[U+000D]\r\nb');
  });

  it('marks exactly the Default_Ignorable_Code_Points the pinned toolchain knows but the four it leaves, the annotation characters, the separators, and the controls', () => {
    const ignorable = /^\p{Default_Ignorable_Code_Point}$/u;
    const control = /^\p{Cc}$/u;
    const left = [0x200c, 0x200d, 0xfe0e, 0xfe0f];
    const differ: string[] = [];
    for (let point = 0; point <= 0x10ffff; point += 1) {
      if (point >= 0xd800 && point <= 0xdfff) {
        continue;
      }

      const character = String.fromCodePoint(point);
      const expected = (ignorable.test(character) && !left.includes(point))
        || (point >= 0xfff9 && point <= 0xfffb)
        || point === 0x2028
        || point === 0x2029
        || (control.test(character) && point !== 0x0009 && point !== 0x000a);
      if (expected !== (plain(character) !== character)) {
        differ.push(mark(point));
      }
    }

    expect(differ).toEqual([]);
    for (const point of left) {
      expect(ignorable.test(String.fromCodePoint(point))).toBe(true);
    }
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

  /** The routes a session reaches with one project, coanda, holding the parcels and the one parcel's flow runs given. */
  const parcelRoutes = (types: unknown[], parcels: unknown[], parcelId: string, runs: unknown[]): Routes => ({
    'POST /portal-sessions': SessionGranted,
    'GET /status': answer(200, statusView()),
    'GET /node': answer(200, nodeView()),
    'GET /projects': answer(200, [projectView()]),
    'GET /attention': answer(200, []),
    'GET /attention/held': answer(200, []),
    'GET /projects/coanda': answer(200, projectView()),
    'GET /flow-runs?project=coanda': answer(200, []),
    'GET /types?project=coanda': answer(200, types),
    'GET /parcels?project=coanda': answer(200, parcels),
    [`GET /flow-runs?project=coanda&parcel=${parcelId}`]: answer(200, runs),
  });

  it('is drawn as literal text in a parcel\'s title, a text field, and a reference address, and never as a link, an image, or a script', async () => {
    const parcelId = '0193a5b2-0000-7000-8000-0000000000aa';
    fakeDaemon(parcelRoutes([typeView()], [parcelView({
      id: parcelId,
      title: Written,
      fields: [
        { name: 'summary', kind: 'text', value: { text: Written } },
        { name: 'link', kind: 'reference', value: { reference: { id: Written, url: Written } } },
        { name: 'site', kind: 'reference', value: { reference: { id: 'site', url: 'https://example.com/' } } },
        { name: 'run', kind: 'reference', value: { reference: { id: 'run', url: 'javascript:alert("address")' } } },
      ],
    })], parcelId, []));

    page = await openPage('/portal/#code=c0de');
    await click(button(page.container, 'Open project'));
    await click(button(page.container, 'Open parcels'));

    const card = page.container.querySelector('article[aria-label="Parcel"]') as HTMLElement;
    const cardTitle = [...card.querySelectorAll('.fact')].find((fact) => fact.querySelector('dt')?.textContent === 'Title')?.querySelector('dd');
    expect(cardTitle?.textContent).toBe(Written);
    expect(cardTitle?.childElementCount).toBe(0);

    await click(button(page.container, 'Open parcel'));
    const view = page.container.querySelector('section[aria-label="Parcel view"]') as HTMLElement;
    const values = [...view.querySelectorAll('dd')];
    const literal = values.filter((dd) => dd.textContent === Written);
    // The title, the text field's value, the reference's id, and its address.
    expect(literal).toHaveLength(4);
    for (const dd of literal) {
      expect(dd.childElementCount).toBe(0);
      expect(dd.closest('[data-authored]')).not.toBeNull();
    }

    expect(values.some((dd) => dd.textContent === 'https://example.com/' && dd.childElementCount === 0)).toBe(true);
    expect(values.some((dd) => dd.textContent === 'javascript:alert("address")' && dd.childElementCount === 0)).toBe(true);
    for (const hostile of Hostile) {
      expect(view.textContent).toContain(hostile);
    }

    expect(page.container.querySelectorAll('a, img, script, iframe, object, embed, [href], [src], [onerror]')).toHaveLength(0);
    expect(document.querySelectorAll('script, a')).toHaveLength(0);
  });

  it('never draws a bidirectional control, zero-width character, or tag character from any string the parcels screens show', async () => {
    const hidden = `Release ${[...Controls, ...Invisible].join('x')} notes`;
    const parcelId = '0193a5b2-0000-7000-8000-0000000000aa';
    const parcels = [
      parcelView({
        id: parcelId,
        type: hidden,
        stage: hidden,
        title: hidden,
        createdBy: hidden,
        origin: hidden,
        resolution: hidden,
        closeReason: hidden,
        fields: [
          { name: hidden, kind: hidden, value: { text: hidden } },
          { name: 'list', kind: 'text-list', value: { items: [hidden] } },
          { name: 'reference', kind: 'reference', value: { reference: { id: hidden, url: hidden } } },
        ],
        relations: [{ kind: hidden, relatedParcelId: '0193a5b2-0000-7000-8000-0000000000bb', flowRunId: null }],
      }),
      parcelView({ id: '0193a5b2-0000-7000-8000-0000000000bb', title: hidden }),
    ];
    fakeDaemon(parcelRoutes(
      [typeView({ name: hidden, stages: [hidden] })],
      parcels,
      parcelId,
      [flowRunView({ flowName: hidden, currentStep: hidden, status: 'paused', steps: [stepView({ step: hidden })] })]));

    page = await openPage('/portal/#code=c0de');
    await click(button(page.container, 'Open project'));
    await click(button(page.container, 'Open parcels'));
    const board = page.container.textContent ?? '';
    for (const character of [...Controls, ...Invisible]) {
      expect(board).not.toContain(character);
    }

    expect(board).toContain('[U+202E]');
    expect(board).toContain('[U+E0041]');

    const view = await openParcelView(page);
    await click(button(view, 'Open flow run'));
    const text = page.container.textContent ?? '';
    for (const character of [...Controls, ...Invisible]) {
      expect(text).not.toContain(character);
    }

    expect(text).toContain('[U+200B]');
    expect(text).toContain('[U+FEFF]');
  });

  it('draws a refusal sentence with a hidden character marked', async () => {
    const parcelId = '0193a5b2-0000-7000-8000-0000000000aa';
    const routes = parcelRoutes([typeView()], [parcelView({ id: parcelId })], parcelId, []);
    routes['GET /types?project=coanda'] = answer(422, { error: `Refused \u202E\u200B here.` });
    fakeDaemon(routes);

    page = await openPage('/portal/#code=c0de');
    await click(button(page.container, 'Open project'));
    await click(button(page.container, 'Open parcels'));

    const notice = page.container.querySelector('.notice-problem [data-authored]');
    expect(notice?.textContent).toContain('Refused [U+202E][U+200B] here.');
  });
});

/** Opens the one parcel the parcels screen lists, from the board. */
async function openParcelView(opened: OpenedPage): Promise<HTMLElement> {
  await click(button(opened.container, 'Open parcel'));
  return opened.container.querySelector('section[aria-label="Parcel view"]') as HTMLElement;
}
