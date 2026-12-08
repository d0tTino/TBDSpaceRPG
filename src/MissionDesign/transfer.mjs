// Two-body, circular, coplanar Hohmann mission model. Units: km, s, kg.
export function planTransfer({mu,originRadius,destinationRadius,phaseDegrees=0,isp=450,wetMass=100000}) {
  const positive = [mu,originRadius,destinationRadius,isp,wetMass];
  if (!positive.every(x=>Number.isFinite(x)&&x>0)||!Number.isFinite(phaseDegrees)||originRadius===destinationRadius) throw new RangeError("Use finite positive parameters and distinct circular orbit radii.");
  const tau=2*Math.PI, wrap=x=>((x%tau)+tau)%tau;
  const r1=originRadius,r2=destinationRadius,a=(r1+r2)/2,e=Math.abs(r2-r1)/(r1+r2);
  const n1=Math.sqrt(mu/r1**3),n2=Math.sqrt(mu/r2**3),duration=Math.PI*Math.sqrt(a**3/mu);
  const departureBurn=Math.sqrt(mu*(2/r1-1/a))-Math.sqrt(mu/r1);
  const arrivalBurn=Math.sqrt(mu/r2)-Math.sqrt(mu*(2/r2-1/a));
  const deltaV=Math.abs(departureBurn)+Math.abs(arrivalBurn);
  const requiredPhase=wrap(Math.PI-n2*duration),currentPhase=wrap(phaseDegrees*Math.PI/180);
  const relativeRate=n2-n1;
  let wait=wrap(Math.sign(relativeRate)*(requiredPhase-currentPhase))/Math.abs(relativeRate);
  if (wait<1e-6 || Math.abs(wait-tau/Math.abs(relativeRate))<1e-6) wait=0;
  const departureAngle=wrap(n1*wait);
  const propellant=wetMass*(-Math.expm1(-deltaV*1000/(9.80665*isp)));
  const synodicPeriod=tau/Math.abs(relativeRate);
  if (![a,e,n1,n2,duration,deltaV,wait,propellant,synodicPeriod].every(Number.isFinite)||e>=1||n1<=0||n2<=0) throw new RangeError("Parameters exceed numeric limits.");
  return {mu,r1,r2,a,e,n1,n2,duration,departureBurn,arrivalBurn,deltaV,requiredPhase,currentPhase,wait,departureAngle,propellant,wetMass,synodicPeriod};
}

export function flightState(plan,fraction) {
  if(!Number.isFinite(fraction)||fraction<0||fraction>1) throw new RangeError("Flight fraction must be in [0,1].");
  const {r1,r2,a,e,n1,n2,duration,departureAngle,requiredPhase}=plan;
  const elapsed=fraction*duration, outward=r2>r1;
  const m0=outward?0:Math.PI,m=m0+Math.PI*fraction;
  let lo=m0,hi=m0+Math.PI;
  for(let i=0;i<55;i++){const mid=(lo+hi)/2;if(mid-e*Math.sin(mid)<m)lo=mid;else hi=mid;}
  const E=fraction===0?m0:fraction===1?m0+Math.PI:(lo+hi)/2;
  const rotation=departureAngle-m0, c=Math.cos(rotation),s=Math.sin(rotation);
  const x=a*(Math.cos(E)-e), y=a*Math.sqrt(1-e*e)*Math.sin(E);
  const point=(r,angle)=>({x:r*Math.cos(angle),y:r*Math.sin(angle)});
  return {elapsed,ship:{x:x*c-y*s,y:x*s+y*c},origin:point(r1,departureAngle+n1*elapsed),destination:point(r2,departureAngle+requiredPhase+n2*elapsed)};
}
