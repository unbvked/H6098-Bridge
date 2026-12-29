// SignalRGB device for the H6098 bridge: a hollow frame with 50 zones around the edge.
// Sends to the local bridge only. The bridge uses these colours when its tray menu says
// "Lights run by: SignalRGB".
import udp from "@SignalRGB/udp";
export function Name(){return "Govee H6098 Canvas";}
export function Publisher(){return "Local";}
export function Version(){return "1.0.0";}
export function Type(){return "network";}
export function Size(){return [32,20];}
// Two canvas points per zone, in the light's own order: left bottom to top (9), top left to right (16),
// right top to bottom (9), bottom right to left (16).
const points=[];
for(let i=0;i<18;i++)points.push([0,18-i]);
for(let i=0;i<32;i++)points.push([i,0]);
for(let i=0;i<18;i++)points.push([31,1+i]);
for(let i=0;i<32;i++)points.push([31-i,19]);
const sides=[["Left",9],["Top",16],["Right",9],["Bottom",16]];
const names=[];
for(const [side,n] of sides)for(let i=0;i<n;i++)names.push(side+" "+(i+1)+"a",side+" "+(i+1)+"b");
export function LedNames(){return names;}
export function LedPositions(){return points.map(p=>[p[0],p[1]]);}
export function DiscoveryService(){
 this.Initialize=function(){
  const info={id:"local-h6098-canvas",name:"Govee H6098 Canvas",ip:"127.0.0.1",paired:true};
  if(!service.getController(info.id))service.addController(info);
  service.announceController(service.getController(info.id));
 };
 this.Update=function(){};
}
let socket;
export function Initialize(){
 device.setName("Govee H6098 Canvas (50 zones)");
 socket=udp.createSocket();
 socket.bind(0);
}
export function Render(){
 const frame=[0x48,0x35,0x30]; // "H50", then 50 RGB colours
 for(let i=0;i<points.length;i+=2){
  const a=device.color(points[i][0],points[i][1]),b=device.color(points[i+1][0],points[i+1][1]);
  for(let k=0;k<3;k++)frame.push(Math.round((a[k]+b[k])/2));
 }
 socket.write(frame,"127.0.0.1",46098);
}
export function Shutdown(){if(socket)socket.close();}
