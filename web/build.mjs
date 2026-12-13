// WebView2 화면용 번들을 만든다. 결과물은 저장소에 같이 넣어 두므로 dotnet build 만으로도 앱이 돈다.
// 다시 만들 때: cd web && npm install && npm run build
import * as esbuild from "esbuild";
import { cpSync, mkdirSync } from "node:fs";

const out = "../TranslationHelper.Main/Web";

// 화면 이름 → 결과 폴더. 레고 화면은 TranslationHelper.Lego 프로젝트에 싣는다(앱 출력에서는 같은 Web 폴더로 모인다).
const pages = {
  editor: out,
  feedback: out,
  lego: "../TranslationHelper.Lego/Web",
};

for (const [name, dir] of Object.entries(pages)) {
  mkdirSync(`${dir}/${name}`, { recursive: true });
  await esbuild.build({
    entryPoints: [`src/${name}.js`],
    bundle: true,
    minify: true,
    format: "iife",
    target: "chrome120",
    outfile: `${dir}/${name}/${name}.js`,
    legalComments: "none",
  });
  cpSync(`src/${name}.html`, `${dir}/${name}/index.html`);
}
cpSync("src/pdf-bridge.js", `${out}/pdfjs/web/pdf-bridge.js`);
console.log("built ->", out);
