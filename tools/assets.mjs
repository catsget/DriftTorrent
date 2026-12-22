import fs from 'node:fs';
import {Resvg} from '@resvg/resvg-js';
import {fileURLToPath} from 'node:url';
process.chdir(fileURLToPath(new URL('.', import.meta.url)));
const list = `layers arrow-down-to-line arrow-up-from-line circle-pause circle-check circle-alert
  search plus settings-2 settings minus square copy x folder folder-open folder-plus hard-drive
  chevron-down chevron-up chevron-right file file-plus-2 magnet link-2 trash-2 check
  pause play rotate-ccw arrow-down-wide-narrow arrow-up arrow-down more-horizontal
  pencil list list-collapse rows-3 network gauge activity file-archive film music-2
  gamepad-2 image package files clock-3 info sun moon infinity clipboard-paste funnel
  circle-play folder-input download upload arrow-left arrows-up-from-line`.split(/\s+/);
const icons = list.map(name=>{
  const raw = fs.readFileSync('node_modules/lucide-static/icons/'+name+'.svg','utf8');
  return '<symbol id="'+name+'" viewBox="0 0 24 24">'+raw.split('<svg')[1].split('>\n').slice(1).join('>\n').split('</svg>')[0].trim()+'</symbol>';
});
fs.writeFileSync('../DriftTorrent/UI/icons.svg','<svg xmlns="http://www.w3.org/2000/svg">\n'+icons.join('\n')+'\n</svg>');
fs.copyFileSync('node_modules/lucide-static/LICENSE', '../DriftTorrent/UI/Lucide.txt');
const logo = fs.readFileSync('../DriftTorrent/UI/mark.svg','utf8');
const files = [16,24,32,48,64,128,256].map(size => new Resvg(logo, {fitTo:{mode:'width', value:size}}).render().asPng());
const header = Buffer.alloc(6+16*files.length);
header.writeUInt16LE(1,2);
header.writeUInt16LE(files.length,4);
let offset=header.length;
files.forEach((buf,i)=>{
  const pos=6+16*i;
  header[pos]=header[pos+1]=buf.readUInt32BE(16)%256;
  header.writeUInt16LE(1,pos+4);
  header.writeUInt16LE(32,pos+6);
  header.writeUInt32LE(buf.length,pos+8);
  header.writeUInt32LE(offset,pos+12);
  offset+=buf.length;
});
fs.writeFileSync('../DriftTorrent/DriftTorrent.ico',Buffer.concat([header,...files]));
