import type { ReactiveController, ReactiveControllerHost, TemplateResult } from 'lit';
import { nothing } from 'lit';

export interface RouteMatch {
  pathname: string;
  search: string;
  params: Record<string, string | undefined>;
  query: URLSearchParams;
}

export interface RouteConfig {
  name: string;
  /** URLPattern pathname syntax, e.g. '/mail/:view', '/mail/:view/thread/:threadId', '/rules' */
  pattern: string;
  render: (match: RouteMatch) => TemplateResult | typeof nothing;
  title?: string | ((match: RouteMatch) => string);
  onEnter?: (match: RouteMatch) => void;
}

export interface ActiveRoute {
  route: RouteConfig;
  match: RouteMatch;
}

interface CompiledRoute {
  config: RouteConfig;
  exec: (pathname: string) => Record<string, string | undefined> | null;
}

interface NativeUrlPatternResult {
  pathname?: { groups?: Record<string, string | undefined> };
}

interface NativeUrlPattern {
  exec(input: { pathname: string }): NativeUrlPatternResult | null;
}

interface NativeUrlPatternConstructor {
  new (init: { pathname: string }): NativeUrlPattern;
}

function compilePathnameMatcher(pattern: string): (pathname: string) => Record<string, string | undefined> | null {
  const UrlPatternCtor = (globalThis as unknown as { URLPattern?: NativeUrlPatternConstructor }).URLPattern;
  if (typeof UrlPatternCtor === 'function') {
    const nativePattern = new UrlPatternCtor({ pathname: pattern });
    return (pathname: string) => {
      const res = nativePattern.exec({ pathname });
      if (!res) return null;
      const groups = res.pathname?.groups ?? {};
      const decoded: Record<string, string | undefined> = {};
      for (const [k, v] of Object.entries(groups)) {
        decoded[k] = v !== undefined ? safeDecode(v) : undefined;
      }
      return decoded;
    };
  }

  // Fallback regex compiler if a runtime lacks globalThis.URLPattern
  const paramNames: string[] = [];
  const regexSrc = pattern
    .replace(/[.+^${}()|[\]\\]/g, '\\$&')
    .replace(/\/:([a-zA-Z0-9_]+)\?/g, (_m, name: string) => {
      paramNames.push(name);
      return '(?:/([^/]+))?';
    })
    .replace(/:([a-zA-Z0-9_]+)/g, (_m, name: string) => {
      paramNames.push(name);
      return '([^/]+)';
    })
    .replace(/\*/g, '(.*)');
  const re = new RegExp(`^${regexSrc}$`);

  return (pathname: string) => {
    const m = re.exec(pathname);
    if (!m) return null;
    const out: Record<string, string | undefined> = {};
    paramNames.forEach((name, idx) => {
      const val = m[idx + 1];
      out[name] = val !== undefined ? safeDecode(val) : undefined;
    });
    return out;
  };
}

function safeDecode(val: string): string {
  try {
    return decodeURIComponent(val);
  } catch {
    return val;
  }
}

/**
 * Lightweight Lit ReactiveController router powered by the Web Standard URLPattern API
 * and native browser History API (pushState / replaceState / popstate).
 */
export class SignetRouter implements ReactiveController {
  private readonly host: ReactiveControllerHost;
  private readonly routes: CompiledRoute[];
  private readonly onRouteChange?: (active: ActiveRoute) => void;

  public current: ActiveRoute | null = null;

  constructor(
    host: ReactiveControllerHost,
    routes: RouteConfig[],
    options?: { onRouteChange?: (active: ActiveRoute) => void }
  ) {
    this.host = host;
    this.routes = routes.map((config) => ({
      config,
      exec: compilePathnameMatcher(config.pattern),
    }));
    this.onRouteChange = options?.onRouteChange;
    this.host.addController(this);
  }

  hostConnected(): void {
    window.addEventListener('popstate', this.handlePopState);
    this.resolveCurrentLocation();
  }

  hostDisconnected(): void {
    window.removeEventListener('popstate', this.handlePopState);
  }

  private handlePopState = () => {
    this.resolveCurrentLocation();
  };

  public goto(path: string, options?: { replace?: boolean }): void {
    const targetUrl = new URL(path, window.location.origin);
    const nextHref = `${targetUrl.pathname}${targetUrl.search}${targetUrl.hash}`;
    const currentHref = `${window.location.pathname}${window.location.search}${window.location.hash}`;

    if (nextHref !== currentHref) {
      if (options?.replace) {
        window.history.replaceState(null, '', nextHref);
      } else {
        window.history.pushState(null, '', nextHref);
      }
    }
    this.resolveCurrentLocation();
  }

  public replace(path: string): void {
    this.goto(path, { replace: true });
  }

  public back(): void {
    window.history.back();
  }

  public resolveCurrentLocation(): void {
    const pathname = window.location.pathname || '/';
    const search = window.location.search || '';
    const query = new URLSearchParams(search);

    for (const compiled of this.routes) {
      const params = compiled.exec(pathname);
      if (params !== null) {
        const match: RouteMatch = { pathname, search, params, query };
        const active: ActiveRoute = { route: compiled.config, match };
        this.current = active;

        if (compiled.config.title) {
          document.title =
            typeof compiled.config.title === 'function'
              ? compiled.config.title(match)
              : compiled.config.title;
        }

        compiled.config.onEnter?.(match);
        this.onRouteChange?.(active);
        this.host.requestUpdate();
        return;
      }
    }

    this.current = null;
    this.host.requestUpdate();
  }

  public outlet(): TemplateResult | typeof nothing {
    if (!this.current) return nothing;
    return this.current.route.render(this.current.match);
  }
}
