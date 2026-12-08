import type { Answer } from '../api/daemon';
import { AuthoredMessage } from './Authored';

/** What went wrong with the last refresh of a screen, if anything did. */
export type Problem =
  | { readonly kind: 'refused'; readonly message: string; readonly sent: boolean }
  | { readonly kind: 'unreachable' };

/** The problem an answer to a read shows, or null when it shows none. */
export function problemOf<T>(answer: Answer<T>): Problem | null {
  switch (answer.kind) {
    case 'refused':
      // A refusal with no status is the page's own: it did not send the call at all.
      return { kind: 'refused', message: answer.message, sent: answer.status !== 0 };
    case 'unreachable':
      return { kind: 'unreachable' };
    default:
      return null;
  }
}

/** The first problem among the answers to one refresh, or null when every read was answered. */
export function firstProblem(answers: readonly Answer<unknown>[]): Problem | null {
  for (const answer of answers) {
    const problem = problemOf(answer);
    if (problem !== null) {
      return problem;
    }
  }

  return null;
}

/** The notice above a screen saying its last refresh went wrong, with a refusal's sentence in an authored region. */
export function ProblemNotice({ problem }: { readonly problem: Problem }) {
  return problem.kind === 'unreachable'
    ? <p className="notice notice-problem" role="alert">The daemon did not answer the last refresh. The page tries again in five seconds.</p>
    : (
      <div className="notice notice-problem" role="alert">
        <p>
          {problem.sent
            ? 'The daemon refused the last refresh. Its message follows.'
            : 'The page did not send part of the last refresh. Its reason follows.'}
        </p>
        <AuthoredMessage message={problem.message} />
      </div>
    );
}
