import * as monaco from 'monaco-editor';

let configured = false;

const SIGNET_CANVAS_DTS = `
interface SignetCanvasThemeInfo {
  baseMode: 'dark' | 'light';
  accent: string;
  bgCanvas: string;
  bgSurface: string;
  textPrimary: string;
  tokens: Record<string, string>;
}

interface SignetCanvasPointer {
  x: number;
  y: number;
  active: boolean;
}

interface SignetCanvasSetupApi {
  canvas: HTMLCanvasElement;
  ctx: CanvasRenderingContext2D;
  width: number;
  height: number;
  dpr: number;
  theme: SignetCanvasThemeInfo;
}

interface SignetCanvasFrame extends SignetCanvasSetupApi {
  /** Elapsed time in seconds since script start */
  time: number;
  /** Delta time in seconds since previous animation frame */
  dt: number;
  /** Live pointer coordinates across the window */
  pointer: SignetCanvasPointer;
}
`;

export function loadMonaco(): typeof monaco {
  if (!configured) {
    configured = true;

    const tsDefaults = monaco.typescript.typescriptDefaults;
    tsDefaults.setCompilerOptions({
      target: monaco.typescript.ScriptTarget.ES2020,
      module: monaco.typescript.ModuleKind.ESNext,
      allowNonTsExtensions: true,
      strict: true,
      noEmit: true,
    });
    tsDefaults.addExtraLib(SIGNET_CANVAS_DTS, 'ts:signet-canvas.d.ts');
  }

  return monaco;
}
