import { dotnet } from './_framework/dotnet.js'

const runtime = await dotnet
  .withApplicationArguments(...[])
  .create();

// Local storage for the work kept between visits and a crash's report (BrowserWorkStore). Storage can be full or
// blocked (some private windows), so a refused write returns false instead of failing.
runtime.setModuleImports('main.js', {
  storage: {
    get: (key) => {
      try { return localStorage.getItem(key); } catch { return null; }
    },
    set: (key, value) => {
      try { localStorage.setItem(key, value); return true; } catch { return false; }
    },
  },
});

await runtime.runMain();
