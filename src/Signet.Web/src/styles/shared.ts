import { css } from 'lit';

/**
 * Shared Shadow DOM reset so box-sizing: border-box applies inside every Lit component
 * (global light-DOM resets do not pierce Shadow DOM boundaries).
 */
export const shadowReset = css`
  *,
  *::before,
  *::after {
    box-sizing: border-box;
  }
`;
