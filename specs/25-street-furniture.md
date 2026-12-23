# SPEC 25 — Mobiliario urbano, adornos sobre la calle y variantes

> **Estado:** Implementado
> **Depende de:** SPEC 06 (Custom Places), SPEC 07 (Minimap), SPEC 21 (Districts), SPEC 24 (Settings assets)
> **Fecha:** 2026-12-23
> **Objetivo:** Que una ciudad pueda tener objetos propios a pie de calle (cabinas, quioscos, farolillos…) sin tocar la escena a mano ni cambiar las ciudades que no los usen.

---

## Contexto y problema

La herramienta solo admite un prefab de farola, uno de papelera, un centro de plaza, un césped y un banco. Todas las ciudades de un juego acaban con las mismas calles y solo se distinguen por los edificios. El primer consumidor es City Races (su SPEC 102).

## Scope

**Dentro:**

- **Variantes** opcionales de centro de plaza, césped y banco (una elección por plaza) y de farola y papelera (una por manzana).
- **Vegetación propia de las plazas**, con su densidad. Vacía, las plazas usan la de la card Vegetation.
- **Street Furniture:** lista de prefab, posición (`Kerb`, `Crossing`, `Plaza`), densidad y distritos.
- **Street Spans:** lista de prefab, densidad y distritos. Cuelgan de lado a lado de la calle, en dos puntos por tramo.
- Validación, ventana, `CityGeneratorInfo` y API (`StreetFurnitureCount`, `StreetSpanCount`), manuales y tests.

**Fuera:** variantes de semáforo, mobiliario animado y efectos.

## Decisiones

- **Generador aleatorio aparte** (`DecorationSeedSalt`): todo lo nuevo sortea con él, y el mobiliario se coloca lo último. Así, sin nada nuevo la ciudad es idéntica, y añadir mobiliario no mueve ni un árbol.
- **La densidad se cuenta sobre toda la ciudad**, no por manzana. Por manzana, una pieza rara se redondearía siempre a cero.
- **Los lados de un Custom Place de esquina quedan libres**, porque ahí está su entrada (una gasolinera, por ejemplo).
- **Un adorno ocupa en el suelo lo que ocupan sus colliders** (los postes). Sus Renderers abarcan toda la calle y bloquearían farolas y árboles. Sin colliders, ni evita ni bloquea nada.
- **Altura mínima de 5,5 m sobre la calzada**, medida con los vértices y recortando cada arista en los bordillos. Por debajo es un error bloqueante.
- **Los adornos no salen en el minimapa**: taparían la calle que cruzan. Se desactiva su grupo durante la captura, como con los vehículos.
- **El mobiliario de plaza se comprueba contra una segunda `ObstacleCache` sin los céspedes**, porque se apoya en ellos.

## Criterios de aceptación

- [x] Con las listas vacías, misma ciudad con la misma semilla.
- [x] Añadir mobiliario y adornos no cambia edificios, plazas, árboles, farolas, papeleras, semáforos ni vehículos.
- [x] Una entrada con distritos no sale de ellos. Ninguna pieza solapa con otra.
- [x] Un adorno demasiado bajo, o con collider sobre la calzada, bloquea la generación.
