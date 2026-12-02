import { useMemo, useRef } from "react";
import { Canvas, useFrame } from "@react-three/fiber";
import { RoundedBox, QuadraticBezierLine } from "@react-three/drei";
import * as THREE from "three";

const BLUE = "#4388FF";
const V = (a) => new THREE.Vector3(...a);

function Phone({ position, rotation }) {
  return (
    <group position={position} rotation={rotation}>
      <RoundedBox args={[0.9, 1.8, 0.09]} radius={0.12} smoothness={4}>
        <meshStandardMaterial color="#2b2e36" metalness={0.65} roughness={0.35} />
      </RoundedBox>
      <mesh position={[0, 0, 0.047]}><planeGeometry args={[0.8, 1.7]} /><meshStandardMaterial color="#0b0d11" emissive="#0f1f45" emissiveIntensity={0.9} /></mesh>
      <mesh position={[-0.08, 0.52, 0.05]}><planeGeometry args={[0.5, 0.09]} /><meshBasicMaterial color={BLUE} /></mesh>
      <mesh position={[-0.14, 0.32, 0.05]}><planeGeometry args={[0.38, 0.06]} /><meshBasicMaterial color="#3a3f4b" /></mesh>
      <mesh position={[-0.11, 0.18, 0.05]}><planeGeometry args={[0.44, 0.06]} /><meshBasicMaterial color="#3a3f4b" /></mesh>
      <mesh position={[0, -0.55, 0.05]}><planeGeometry args={[0.56, 0.16]} /><meshBasicMaterial color="#1b3f86" /></mesh>
    </group>
  );
}

function Laptop({ position }) {
  return (
    <group position={position}>
      <RoundedBox args={[2.5, 0.07, 1.6]} radius={0.03} position={[0, -0.55, 0.3]}>
        <meshStandardMaterial color="#2b2e36" metalness={0.7} roughness={0.35} />
      </RoundedBox>
      <group position={[0, -0.52, -0.48]} rotation={[-0.2, 0, 0]}>
        <RoundedBox args={[2.5, 1.55, 0.06]} radius={0.04} position={[0, 0.78, 0]}>
          <meshStandardMaterial color="#2b2e36" metalness={0.7} roughness={0.35} />
        </RoundedBox>
        <mesh position={[0, 0.78, 0.035]}><planeGeometry args={[2.34, 1.4]} /><meshStandardMaterial color="#0b0d11" emissive="#0f1f45" emissiveIntensity={0.9} /></mesh>
        <mesh position={[-0.55, 1.1, 0.04]}><planeGeometry args={[0.9, 0.12]} /><meshBasicMaterial color={BLUE} /></mesh>
        <mesh position={[-0.7, 0.85, 0.04]}><planeGeometry args={[0.6, 0.08]} /><meshBasicMaterial color="#3a3f4b" /></mesh>
        <mesh position={[-0.62, 0.68, 0.04]}><planeGeometry args={[0.76, 0.08]} /><meshBasicMaterial color="#3a3f4b" /></mesh>
      </group>
    </group>
  );
}

// a small file chip travelling along a curve
function Packet({ curve, offset, speed, size = 0.11, color = BLUE }) {
  const ref = useRef();
  useFrame(({ clock }) => {
    if (!ref.current) return;
    const t = (clock.elapsedTime * speed + offset) % 1;
    ref.current.position.copy(curve.getPoint(t));
    ref.current.scale.setScalar(Math.sin(Math.PI * t) * 0.9 + 0.1);
  });
  return <mesh ref={ref}><boxGeometry args={[size, size * 1.25, size * 0.3]} /><meshBasicMaterial color={color} /></mesh>;
}

function Link({ a, m, b, dim, packets = 3, speed = 0.22 }) {
  const curve = useMemo(() => new THREE.QuadraticBezierCurve3(V(a), V(m), V(b)), [a, m, b]);
  return (
    <group>
      <QuadraticBezierLine start={a} mid={m} end={b} color={dim ? "#343840" : BLUE} lineWidth={dim ? 1 : 1.6} transparent opacity={dim ? 0.8 : 0.55} />
      {Array.from({ length: packets }, (_, i) => <Packet key={i} curve={curve} offset={i / packets} speed={speed} color={dim ? "#A6A9B0" : BLUE} />)}
    </group>
  );
}

function Rig({ animate }) {
  const g = useRef();
  useFrame(({ clock, pointer }) => {
    if (!g.current || !animate) return;
    g.current.rotation.y = Math.sin(clock.elapsedTime * 0.35) * 0.14 + pointer.x * 0.18;
    g.current.rotation.x = pointer.y * -0.06;
  });
  return (
    <group ref={g}>
      <Phone position={[-3.2, -0.2, 0.2]} rotation={[0, 0.5, 0.04]} />
      <Laptop position={[0, 0, 0]} />
      <Phone position={[3.2, 0.5, -0.6]} rotation={[0, -0.5, -0.04]} />
      <Link a={[-2.7, 0, 0.35]} m={[-1.9, 1.1, 0.7]} b={[-1.3, 0.3, 0.2]} />
      <Link a={[1.3, 0.4, 0.1]} m={[2.1, 1.5, 0]} b={[2.75, 0.9, -0.45]} />
      <Link a={[-2.9, 0.75, 0.1]} m={[0, 2.8, -1.2]} b={[2.9, 1.5, -0.6]} dim packets={2} speed={0.14} />
    </group>
  );
}

export default function Scene3D({ animate = true }) {
  return (
    <Canvas dpr={[1, 1.75]} camera={{ position: [0, 0.9, 8], fov: 38 }} frameloop={animate ? "always" : "demand"} gl={{ antialias: true, alpha: true, powerPreference: "low-power" }} aria-label="3D scene: an Android phone, a Windows laptop and a second phone connected by file transfer paths">
      <ambientLight intensity={0.7} />
      <directionalLight position={[3, 5, 6]} intensity={1.4} />
      <pointLight position={[0, 1, 3]} intensity={5} color={BLUE} distance={9} />
      <Rig animate={animate} />
    </Canvas>
  );
}
