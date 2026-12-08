import { createRoot, type Root } from 'react-dom/client';
import { openSession } from './api/daemon';
import { takeCode } from './fragment';
import { App } from './ui/App';

/**
 * Starts the page: reads the code from the address's fragment and clears the fragment, then, only when there was a
 * code, trades it for a portal session, and draws the page. Nothing is requested before the fragment is cleared, and
 * nothing at all when the address carries no code.
 */
export function boot(view: Window, container: Element): Root {
  const code = takeCode(view.location, view.history);
  const opening = code === null
    ? null
    : openSession(code);
  const root = createRoot(container);
  root.render(<App opening={opening} />);
  return root;
}
