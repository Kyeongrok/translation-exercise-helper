// WebView2 화면용 번들을 만든다. 결과물은 저장소에 같이 넣어 두므로 dotnet build 만으로도 앱이 돈다.
// 다시 만들 때: cd web && npm install && npm run build
import * as esbuild from "esbuild";
import { cpSync, mkdirSync } from "node:fs";

const out = "../TranslationHelper.Main/Web";

for (const name of ["editor", "feedback"]) {
  mkdirSync(`${out}/${name}`, { recursive: true });
  await esbuild.build({
    entryPoints: [`src/${name}.js`],
    bundle: true,
    minify: true,
    format: "iife",
    target: "chrome120",
    outfile: `${out}/${name}/${name}.js`,
    legalComments: "none",
  });
  cpSync(`src/${name}.html`, `${out}/${name}/index.html`);
}
cpSync("src/pdf-bridge.js", `${out}/pdfjs/web/pdf-bridge.js`);
console.log("built ->", out);
