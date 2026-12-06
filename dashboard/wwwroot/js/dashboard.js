"use strict";

const secciones = { resumen: "Resumen general", productos: "Análisis de productos", opiniones: "Consulta de opiniones" };
const estado = { seccion: "", filtros: {}, opciones: null, paginas: { productos: 1, opiniones: 1 }, activa: null };
const tamanoPagina = 10;
const graficos = new Map();
const $ = id => document.getElementById(id);
const formulario = $("formulario");
const entero = new Intl.NumberFormat("es-VE");
const decimal = new Intl.NumberFormat("es-VE", { maximumFractionDigits: 3 });
const porcentaje = new Intl.NumberFormat("es-VE", { maximumFractionDigits: 2 });
const calendario = new Intl.DateTimeFormat("es-VE", { dateStyle: "medium", timeZone: "UTC" });
const mes = new Intl.DateTimeFormat("es-VE", { month: "short", year: "2-digit", timeZone: "UTC" });
const azul = "#2c68d7";
const verde = "#148663";
const sentimientos = [
    ["positivas", "Positivas", "positiva", "#15946d"],
    ["negativas", "Negativas", "negativa", "#d35664"],
    ["neutras", "Neutras", "neutra", "#718096"],
    ["sinClasificar", "Sin clasificar", "sin-clasificar", "#a1702b"]
];
const nombresFuente = new Map([
    ["ENCUESTAS", "Encuestas internas"], ["RESENAS_WEB", "Reseñas web"], ["REDES_SOCIALES", "Redes sociales"]
]);

function fuente(f) { return nombresFuente.get(f.codigo) ?? f.nombre; }
function fecha(valor) { return valor ? calendario.format(new Date(valor + "T00:00:00Z")) : "Sin fecha"; }
function puntaje(valor) { return valor == null ? "Sin datos" : decimal.format(valor) + " / 5"; }
function tasa(valor) { return valor == null ? "Sin datos" : porcentaje.format(valor) + " %"; }
function clasificadas(i) { return i.totalOpiniones - i.sentimientos.sinClasificar; }
function texto(id, valor) { $(id).textContent = valor; }

function nodo(tipo, valor, clase) {
    const elemento = document.createElement(tipo);
    if (valor != null) elemento.textContent = valor;
    if (clase) elemento.className = clase;
    return elemento;
}

async function consultar(recurso, filtro, signal, extras = {}) {
    const parametros = new URLSearchParams({ ...filtro, ...extras });
    const consulta = parametros.size ? "?" + parametros : "";
    const respuesta = await fetch("/datos/" + recurso + consulta, { signal, cache: "no-store" });
    if (!respuesta.ok) {
        const problema = await respuesta.json().catch(() => null);
        throw new Error(problema?.title ?? "No se pudo completar la consulta.");
    }
    return respuesta.json();
}

function orden() { return { orden: $("orden-producto").value, direccion: $("direccion-producto").value }; }

async function cargarVista(seccion, filtros, signal, soloTabla) {
    const pedir = (recurso, extras) => consultar(recurso, filtros, signal, extras);
    const paginar = () => pedir(seccion, { pagina: estado.paginas[seccion], tamanoPagina, ...(seccion === "productos" ? orden() : {}) });
    switch (seccion) {
        case "resumen":
            return Promise.all([pedir("resumen"), pedir("sentimientos"), pedir("fuentes"), pedir("tendencias")]);
        case "productos":
            if (soloTabla) return [await paginar()];
            return Promise.all([paginar(), pedir("productos", { pagina: 1, tamanoPagina: 10, orden: "opiniones", direccion: "desc" })]);
        case "opiniones":
            return [await paginar()];
    }
}

async function actualizar(soloTabla = false) {
    estado.activa?.abort();
    const controlador = new AbortController();
    estado.activa = controlador;
    const { seccion, filtros } = estado;
    const panel = $(seccion);
    const parcial = soloTabla && !panel.hidden;
    $("error").hidden = true;
    $("vacio").hidden = true;
    $("imprimir").disabled = true;
    if (parcial) {
        texto("anuncio", "Cargando página…");
        panel.querySelector(".listado").setAttribute("aria-busy", "true");
    } else {
        for (const nombre of Object.keys(secciones)) {
            $(nombre).hidden = true;
            $(nombre).querySelector(".listado")?.removeAttribute("aria-busy");
        }
        for (const grafico of graficos.values()) grafico.destroy();
        graficos.clear();
        $("carga").hidden = false;
    }

    try {
        const [opciones, datos] = await Promise.all([
            estado.opciones ?? consultar("filtros", {}, controlador.signal),
            cargarVista(seccion, filtros, controlador.signal, parcial)
        ]);
        if (controlador.signal.aborted) return;
        if (!estado.opciones) mostrarOpciones(opciones);
        panel.hidden = false;
        let total;
        if (seccion === "resumen") {
            total = mostrarResumen(...datos);
        } else {
            const [pagina, top] = datos;
            if (top) mostrarTop(top.elementos);
            total = mostrarPagina(seccion, pagina);
        }
        $("vacio").hidden = total > 0;
        texto("anuncio", total ? entero.format(total) + " resultados." : "Sin resultados.");
        $("imprimir").disabled = false;
    } catch (error) {
        if (controlador.signal.aborted) return;
        controlador.abort();
        panel.hidden = true;
        $("error").hidden = false;
        texto("mensaje-error", error instanceof TypeError ? "No se pudo conectar con el tablero." : error.message);
    } finally {
        if (estado.activa === controlador) {
            estado.activa = null;
            $("carga").hidden = true;
            panel.querySelector(".listado")?.removeAttribute("aria-busy");
        }
    }
}

function mostrarOpciones(opciones) {
    estado.opciones = opciones;
    function cargar(nombre, elementos) {
        const select = formulario.elements[nombre];
        const seleccionado = select.value;
        for (const [key, etiqueta] of elementos) select.add(new Option(etiqueta, key));
        if (seleccionado) select.value = seleccionado;
    }
    cargar("fuenteKey", opciones.fuentes.map(f => [f.fuenteKey, fuente(f)]));
    cargar("productoKey", opciones.productos.map(p => [p.productoKey, p.etiqueta]));
    const clases = opciones.clasificaciones.map(c => [c.clasificacionKey, c.nombre]);
    if (opciones.incluyeSinClasificar) clases.push(["sinClasificar", "Sin clasificar"]);
    cargar("clasificacion", clases);
    if (opciones.fechaInicial && opciones.fechaFinal) {
        texto("periodo", "Datos disponibles del " + fecha(opciones.fechaInicial) + " al " + fecha(opciones.fechaFinal));
        $("periodo").hidden = false;
    }
}

function seleccionarSeccion(enfocar) {
    const hash = location.hash.slice(1);
    const seccion = Object.hasOwn(secciones, hash) ? hash : "resumen";
    if (estado.seccion === seccion) return;
    estado.seccion = seccion;
    texto("titulo-seccion", secciones[seccion]);
    texto("titulo-impreso", secciones[seccion]);
    $("imprimir").hidden = seccion === "opiniones";
    for (const enlace of document.querySelectorAll("[data-nav]")) {
        if (enlace.dataset.nav === seccion) enlace.setAttribute("aria-current", "page");
        else enlace.removeAttribute("aria-current");
    }
    if (enfocar) {
        window.scrollTo(0, 0);
        $("titulo-seccion").focus({ preventScroll: true });
    }
    actualizar();
}

function aplicarFiltros() {
    const { fechaInicial: inicio, fechaFinal: fin } = formulario.elements;
    const esInvalida = campo => campo.validity.badInput || Boolean(campo.value && !/^\d{4}-\d{2}-\d{2}$/.test(campo.value));
    const inicioInvalido = esInvalida(inicio);
    const finInvalido = esInvalida(fin);
    const invertido = inicio.value && fin.value && inicio.value > fin.value;
    const error = inicioInvalido || finInvalido ? "Indica fechas válidas."
        : invertido ? "La fecha final debe ser igual o posterior a la inicial." : "";
    $("error-filtro").hidden = !error;
    texto("error-filtro", error);
    inicio.setAttribute("aria-invalid", String(inicioInvalido));
    fin.setAttribute("aria-invalid", String(finInvalido || Boolean(invertido)));
    if (error) {
        (inicioInvalido ? inicio : fin).focus();
        return;
    }

    const filtros = {};
    const etiquetas = [];
    for (const [nombre, valor] of new FormData(formulario)) {
        if (!valor) continue;
        const campo = formulario.elements[nombre];
        if (nombre === "clasificacion") {
            if (valor === "sinClasificar") filtros.sinClasificar = "true";
            else filtros.clasificacionKey = valor;
        } else filtros[nombre] = valor;
        etiquetas.push(campo.labels[0].firstChild.textContent.trim() + " · " +
            (campo.type === "date" ? fecha(valor) : campo.selectedOptions[0].textContent));
    }
    estado.filtros = filtros;
    estado.paginas = { productos: 1, opiniones: 1 };
    $("numero-filtros").hidden = !etiquetas.length;
    texto("numero-filtros", etiquetas.length + (etiquetas.length === 1 ? " activo" : " activos"));
    texto("filtros-impresos", etiquetas.length ? "Filtros aplicados  |  " + etiquetas.join("  •  ") : "Filtros aplicados  |  Todos los datos disponibles");
    actualizar();
}

function dibujar(id, tipo, etiquetas, series, opciones = {}) {
    const canvas = $(id);
    const vacio = series.every(s => s.data.every(valor => valor == null));
    canvas.hidden = vacio;
    canvas.nextElementSibling.hidden = !vacio;
    if (vacio) return;

    graficos.set(id, new Chart(canvas, {
        type: tipo,
        data: { labels: etiquetas, datasets: series },
        options: {
            responsive: true,
            maintainAspectRatio: false,
            animation: false,
            locale: "es-VE",
            ...opciones,
            plugins: {
                legend: { display: series.length > 1, labels: { usePointStyle: true, boxWidth: 8 } },
                ...opciones.plugins
            }
        }
    }));
}

function serieLinea(etiqueta, datos, color, opciones = {}) {
    return { label: etiqueta, data: datos, borderColor: color, backgroundColor: color, borderWidth: 2,
        pointRadius: 3, pointHoverRadius: 5, tension: .22, ...opciones };
}

function mostrarResumen(resumen, distribucion, fuentes, tendencias) {
    const i = resumen.indicadores;
    texto("kpi-total", entero.format(i.totalOpiniones));
    texto("kpi-clientes", entero.format(resumen.clientesIdentificados));
    texto("kpi-productos", entero.format(resumen.productosConOpiniones));
    texto("kpi-promedio", puntaje(i.puntuacionPromedio));
    texto("kpi-satisfaccion", tasa(i.satisfaccionPorPuntuacion));
    texto("kpi-positividad", tasa(i.positividadPorSentimiento));
    texto("base-promedio", entero.format(i.conPuntuacion) + " opiniones con puntuación");
    texto("base-satisfaccion", "Puntuación ≥ 4 · Base de " + entero.format(i.conPuntuacion) + " puntuadas");
    texto("base-positividad", "Sentimiento positivo · Base de " + entero.format(clasificadas(i)) + " clasificadas");
    texto("meses", entero.format(tendencias.length) + (tendencias.length === 1 ? " mes con opiniones" : " meses con opiniones"));
    texto("cobertura", entero.format(i.conPuntuacion) + " con puntuación · " + entero.format(i.sinPuntuacion) + " sin puntuación");

    const meses = tendencias.map(t => mes.format(new Date(t.mes + "T00:00:00Z")));
    const mensual = tendencias.map(t => t.indicadores);
    dibujar("grafico-volumen", "line", meses, [
        serieLinea("Opiniones", mensual.map(m => m.totalOpiniones), azul, { backgroundColor: "#2c68d718", fill: true })
    ], { scales: { y: { beginAtZero: true, ticks: { precision: 0 } } } });

    dibujar("grafico-metricas", "line", meses, [
        serieLinea("Satisfacción", mensual.map(m => m.satisfaccionPorPuntuacion), azul),
        serieLinea("Positividad", mensual.map(m => m.positividadPorSentimiento), verde)
    ], {
        scales: { y: ejePorcentaje() },
        plugins: { tooltip: ayudaMetricas(mensual, "y") }
    });

    const valores = sentimientos.map(([campo]) => distribucion[campo]);
    dibujar("grafico-sentimientos", "doughnut", sentimientos.map(([, nombre]) => nombre), [
        { data: i.totalOpiniones ? valores : [], backgroundColor: sentimientos.map(([, , , color]) => color), borderWidth: 2 }
    ], { cutout: "72%" });
    $("leyenda-sentimientos").replaceChildren(...sentimientos.map(([, etiqueta, clase], indice) => {
        const elemento = nodo("li");
        elemento.append(nodo("span", null, "punto " + clase), nodo("span", etiqueta), nodo("strong", entero.format(valores[indice])));
        return elemento;
    }));

    const nombres = fuentes.map(f => fuente(f.fuente));
    const conteos = fuentes.map(f => f.indicadores.totalOpiniones);
    $("grafico-fuentes").setAttribute("aria-label", nombres.map((nombre, n) => nombre + " · " + entero.format(conteos[n])).join(", ") || "Sin datos por fuente");
    dibujar("grafico-fuentes", "bar", nombres, [{ label: "Opiniones", data: conteos, backgroundColor: [azul, "#6193ed", "#19488e"], borderRadius: 4 }],
        { indexAxis: "y", scales: { x: { beginAtZero: true, ticks: { precision: 0 } } } });

    dibujar("grafico-cobertura", "bar", [""], [
        { label: "Con puntuación", data: i.totalOpiniones ? [i.conPuntuacion] : [], backgroundColor: azul },
        { label: "Sin puntuación", data: i.totalOpiniones ? [i.sinPuntuacion] : [], backgroundColor: "#8194af" }
    ], { indexAxis: "y", scales: { x: { stacked: true, ticks: { precision: 0 } }, y: { stacked: true, display: false } } });
    return i.totalOpiniones;
}

function ejePorcentaje() {
    return { min: 0, max: 100, ticks: { callback: valor => valor + " %" } };
}

function ayudaMetricas(filas, eje) {
    return {
        callbacks: {
            label: item => {
                const i = filas[item.dataIndex];
                const base = item.datasetIndex === 0 ? i.conPuntuacion : clasificadas(i);
                const tipo = item.datasetIndex === 0 ? " puntuadas" : " clasificadas";
                return item.dataset.label + " · " + tasa(item.parsed[eje]) + " (" + entero.format(base) + tipo + ")";
            }
        }
    };
}

function mostrarTop(top) {
    const etiquetas = top.map(p => p.producto.etiqueta);
    const filas = top.map(p => p.indicadores);
    const conteos = filas.map(i => i.totalOpiniones);
    const conVolumen = etiquetas.map((e, indice) => e + " · " + entero.format(conteos[indice]));
    dibujar("grafico-top", "bar", etiquetas, [{ label: "Opiniones", data: conteos, backgroundColor: azul, borderRadius: 4 }],
        { indexAxis: "y", scales: { x: { beginAtZero: true, ticks: { precision: 0 } } } });
    dibujar("grafico-producto-metricas", "bar", conVolumen, [
        { label: "Satisfacción", data: filas.map(i => i.satisfaccionPorPuntuacion), backgroundColor: azul },
        { label: "Positividad", data: filas.map(i => i.positividadPorSentimiento), backgroundColor: verde }
    ], { indexAxis: "y", scales: { x: ejePorcentaje() }, plugins: { tooltip: ayudaMetricas(filas, "x") } });
    dibujar("grafico-producto-sentimientos", "bar", etiquetas, sentimientos.map(([campo, etiqueta, , color]) => ({
        label: etiqueta, data: filas.map(i => i.sentimientos[campo]), backgroundColor: color
    })), { indexAxis: "y", scales: { x: { stacked: true, ticks: { precision: 0 } }, y: { stacked: true } } });
}

function mostrarPagina(seccion, datos) {
    const esProducto = seccion === "productos";
    const tbody = $("filas-" + seccion);
    tbody.replaceChildren(...datos.elementos.map(esProducto ? filaProducto : filaOpinion));
    if (!datos.elementos.length) {
        const fila = tbody.insertRow();
        const celda = fila.insertCell();
        celda.colSpan = esProducto ? 9 : 7;
        celda.textContent = "No hay registros para mostrar.";
    }
    const paginas = Math.max(1, Math.ceil(datos.total / datos.tamanoPagina));
    const total = entero.format(datos.total) + (esProducto ? " productos" : " opiniones");
    texto("pagina-" + seccion, total + " · Página " + entero.format(datos.pagina) + " de " + entero.format(paginas));
    $(seccion).querySelector('[data-paso="-1"]').disabled = datos.pagina <= 1;
    $(seccion).querySelector('[data-paso="1"]').disabled = datos.pagina >= paginas;
    return datos.total;
}

function filaProducto({ producto, indicadores: i }) {
    const fila = nodo("tr");
    const nombre = nodo("td");
    nombre.append(nodo("strong", producto.etiqueta), nodo("small", "ID " + producto.productoIdOriginal));
    fila.append(nombre, nodo("td", producto.sistemaOrigen));
    for (const n of [i.totalOpiniones, i.sentimientos.positivas, i.sentimientos.negativas, i.sentimientos.neutras]) {
        fila.append(nodo("td", entero.format(n), "numero"));
    }
    fila.append(nodo("td", puntaje(i.puntuacionPromedio), "numero"));
    for (const [valor, base] of [
        [i.satisfaccionPorPuntuacion, entero.format(i.conPuntuacion) + " puntuadas"],
        [i.positividadPorSentimiento, entero.format(clasificadas(i)) + " clasificadas"]
    ]) {
        const celda = nodo("td", null, "numero");
        celda.append(nodo("strong", tasa(valor)), nodo("small", base));
        fila.append(celda);
    }
    return fila;
}

function filaOpinion(opinion) {
    const fila = nodo("tr");
    const comentario = (opinion.comentario ?? "").trim()
        .replace(/[\p{L}\p{N}._+%'-]+@[\p{L}\p{N}.-]+\.\p{L}{2,}/gu, "[correo oculto]");
    const cuerpo = nodo("td", null, "comentario");
    if (comentario.length > 160) {
        const detalle = nodo("details");
        detalle.append(nodo("summary", comentario.slice(0, 150) + "…"), nodo("p", comentario));
        cuerpo.append(detalle);
    } else cuerpo.textContent = comentario || "Sin comentario";

    const nombre = opinion.clasificacion?.nombre;
    const clase = sentimientos.find(([, , valor]) => nombre?.toLowerCase() === valor)?.[2] ?? "sin-clasificar";
    const marca = nodo("td");
    marca.append(nodo("span", nombre ?? "Sin clasificar", "sentimiento " + clase));
    fila.append(nodo("td", opinion.opinionIdOriginal), nodo("td", fecha(opinion.fecha)), nodo("td", fuente(opinion.fuente)),
        nodo("td", opinion.producto?.etiqueta ?? "Sin producto"), cuerpo, marca, nodo("td", puntaje(opinion.puntaje)));
    return fila;
}

formulario.addEventListener("submit", evento => {
    evento.preventDefault();
    aplicarFiltros();
});
$("restablecer").addEventListener("click", () => {
    formulario.reset();
    aplicarFiltros();
});
$("reintentar").addEventListener("click", () => actualizar());
for (const select of [$("orden-producto"), $("direccion-producto")]) {
    select.addEventListener("change", () => {
        estado.paginas.productos = 1;
        actualizar(true);
    });
}
for (const boton of document.querySelectorAll("[data-paso]")) {
    boton.addEventListener("click", () => {
        if (estado.activa) return;
        estado.paginas[boton.dataset.seccion] += Number(boton.dataset.paso);
        actualizar(true);
    });
}
$("imprimir").addEventListener("click", () => window.print());
window.addEventListener("beforeprint", () => {
    for (const grafico of graficos.values()) {
        const contenedor = grafico.canvas.parentElement;
        if (contenedor.clientWidth) grafico.resize(contenedor.clientWidth, contenedor.clientHeight);
    }
});
window.addEventListener("afterprint", () => {
    for (const grafico of graficos.values()) grafico.resize();
});
window.addEventListener("hashchange", () => seleccionarSeccion(true));
texto("filtros-impresos", "Filtros aplicados  |  Todos los datos disponibles");
seleccionarSeccion(false);
