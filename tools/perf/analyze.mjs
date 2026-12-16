// node analyze.mjs <run folder>: writes <capture>.raw.txt beside every .raw capture, using the Unity 2019.1 editor.
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ROOT } from './perf.mjs';
const editor = process.env.UNITY_EDITOR || 'D:\\Program Files\\Unity\\Editor\\Unity.exe';
const project = path.join(ROOT, 'analyzer');
fs.mkdirSync(path.join(project, 'Assets', 'Editor'), { recursive: true });
fs.copyFileSync(path.join(path.dirname(fileURLToPath(import.meta.url)), 'analyzer', 'AnalyzeProfile.cs'), path.join(project, 'Assets', 'Editor', 'AnalyzeProfile.cs'));
const log = path.join(project, 'editor.log');
const r = spawnSync(editor, ['-batchmode', '-nographics', '-projectPath', project, '-logFile', log, '-executeMethod', 'AnalyzeProfile.Run', '-captures', path.resolve(process.argv[2])], { timeout: 540000 });
console.log('exit', r.status, fs.readFileSync(log, 'utf8').split('\n').filter(l => /ANALYZ|error CS|license|Aborting/i.test(l)).slice(0, 12).join('\n'));
