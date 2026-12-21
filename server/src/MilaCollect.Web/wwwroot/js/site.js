// MilaCollect: só o essencial (cabeçalho ao rolar e revelação das seções). Sem dependências.
(function () {
    // Página aberta pelo app (WebView): "Gerar PDF" chama a impressão do Android (o app intercepta este endereço).
    if (document.querySelector('[data-modo-app]'))
        window.MilaApp = { imprimir: function () { location.href = 'milacollect-imprimir://painel'; } };
    var topo = document.querySelector('[data-topo]');
    if (topo && document.querySelector('.hero')) {
        var marcar = function () { topo.classList.toggle('rolado', window.scrollY > 40); };
        marcar();
        window.addEventListener('scroll', marcar, { passive: true });
    }

    var itens = document.querySelectorAll('.revelar');
    var reduzir = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    if (!('IntersectionObserver' in window) || reduzir) {
        itens.forEach(function (el) { el.classList.add('visivel'); });
        return;
    }
    var obs = new IntersectionObserver(function (entradas) {
        entradas.forEach(function (e) {
            if (e.isIntersecting) {
                e.target.classList.add('visivel');
                obs.unobserve(e.target);
            }
        });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.12 });
    itens.forEach(function (el) { obs.observe(el); });
})();

// Painel: copiar link/código e confirmar ações destrutivas.
document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-copiar]');
    if (b) {
        var alvo = document.querySelector(b.getAttribute('data-copiar'));
        if (!alvo) return;
        var texto = alvo.textContent.trim();
        var feito = function () { var t = b.textContent; b.textContent = 'Copiado!'; setTimeout(function () { b.textContent = t; }, 1600); };
        if (navigator.clipboard) navigator.clipboard.writeText(texto).then(feito, function () { prompt('Copie:', texto); });
        else prompt('Copie:', texto);
        return;
    }
    var c = e.target.closest('[data-confirmar]');
    if (c && !confirm(c.getAttribute('data-confirmar'))) e.preventDefault();
});

// Menus suspensos (<details>): avatar, ⋮ dos cartões, "Ações" da administração, "Importar".
// Um aberto por vez; fecha ao tocar fora, ao abrir outro, ao escolher um item e com Esc (o foco volta ao botão).
// Dentro de área com rolagem (tabelas), a lista é posicionada fora dela (fixed) e abre para cima se faltar espaço.
(function () {
    var SELETOR = 'details.conta, details.menu-cartao, details.menu-acoes, details.importar';
    var LISTA = '.conta-menu, .menu-cartao-lista, .menu-lista';
    var abertos = function () { return document.querySelectorAll(SELETOR.split(', ').map(function (s) { return s + '[open]'; }).join(', ')); };
    var fechar = function (d) {
        d.removeAttribute('open');
        var lista = d.querySelector(LISTA);
        if (lista && lista.dataset.fixo) { lista.style.cssText = ''; delete lista.dataset.fixo; }
    };
    var posicionar = function (d) {
        var lista = d.querySelector(LISTA);
        if (!lista || !d.closest('.tabela-rolagem')) return;
        var botao = d.querySelector('summary').getBoundingClientRect();
        lista.dataset.fixo = '1';
        lista.style.position = 'fixed';
        lista.style.right = 'auto';
        lista.style.top = '0px';
        lista.style.left = '0px';
        var alt = lista.offsetHeight, larg = lista.offsetWidth;
        var embaixo = window.innerHeight - botao.bottom;
        var top = (embaixo < alt + 12 && botao.top > embaixo) ? botao.top - alt - 6 : botao.bottom + 6;
        var left = Math.max(8, Math.min(botao.right - larg, window.innerWidth - larg - 8));
        lista.style.top = Math.max(8, top) + 'px';
        lista.style.left = left + 'px';
    };
    document.querySelectorAll(SELETOR).forEach(function (d) {
        var s = d.querySelector('summary');
        if (s) s.setAttribute('aria-expanded', d.open ? 'true' : 'false');
    });
    document.addEventListener('toggle', function (e) {
        var d = e.target;
        if (!(d instanceof HTMLDetailsElement) || !d.matches(SELETOR)) return;
        var s = d.querySelector('summary');
        if (s) s.setAttribute('aria-expanded', d.open ? 'true' : 'false');
        if (d.open) {
            abertos().forEach(function (o) { if (o !== d && !o.contains(d)) fechar(o); });
            posicionar(d);
        } else {
            var lista = d.querySelector(LISTA);
            if (lista && lista.dataset.fixo) { lista.style.cssText = ''; delete lista.dataset.fixo; }
        }
    }, true);
    document.addEventListener('click', function (e) {
        abertos().forEach(function (d) {
            if (!d.contains(e.target)) { fechar(d); return; }
            // Escolheu um item (link ou botão dentro da lista): fecha. Formulários (Importar) continuam abertos.
            var item = e.target.closest('a, button');
            if (item && !d.matches('details.importar') && d.querySelector(LISTA) && d.querySelector(LISTA).contains(item))
                setTimeout(function () { fechar(d); }, 0);
        });
    });
    document.addEventListener('keydown', function (e) {
        if (e.key !== 'Escape') return;
        abertos().forEach(function (d) { fechar(d); var s = d.querySelector('summary'); if (s) s.focus(); });
    });
    // Lista posicionada fora da tabela: acompanha o botão ao rolar; se o botão sair da tela, fecha.
    var reposicionar = function () {
        abertos().forEach(function (d) {
            var l = d.querySelector(LISTA);
            if (!l || !l.dataset.fixo) return;
            var b = d.querySelector('summary').getBoundingClientRect();
            if (b.bottom < 0 || b.top > window.innerHeight) fechar(d); else posicionar(d);
        });
    };
    window.addEventListener('scroll', reposicionar, { passive: true, capture: true });
    window.addEventListener('resize', reposicionar);
})();

// Números que contam de 0 até o valor ao entrar na tela (uma vez só). O HTML já traz o valor final
// (busca, leitores de tela e quem está sem JS); aqui só anima. Formato brasileiro e prefixo/sufixo mantidos.
(function () {
    var alvos = document.querySelectorAll('[data-contar]');
    if (!alvos.length || !('IntersectionObserver' in window)) return;
    if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    var duracao = 1500;
    var fmt = function (v, casas) {
        return v.toLocaleString('pt-BR', { minimumFractionDigits: casas, maximumFractionDigits: casas });
    };
    var itens = [];
    alvos.forEach(function (el) {
        var texto = el.textContent.trim();
        var m = texto.match(/^([^\d]*)([\d.]+(?:,\d+)?)(.*)$/);
        if (!m) return;
        var numero = m[2];
        var casas = numero.indexOf(',') >= 0 ? numero.split(',')[1].length : 0;
        var valor = parseFloat(numero.replace(/\./g, '').replace(',', '.'));
        if (!isFinite(valor)) return;
        // Largura do valor final reservada: o layout não pula enquanto os dígitos mudam.
        el.style.display = 'inline-block';
        el.style.minWidth = el.getBoundingClientRect().width + 'px';
        el.setAttribute('aria-label', texto);
        itens.push({ el: el, antes: m[1], depois: m[3], valor: valor, casas: casas, texto: texto });
        el.textContent = m[1] + fmt(0, casas) + m[3];
    });
    var animar = function (it) {
        var inicio = null;
        var passo = function (t) {
            if (inicio === null) inicio = t;
            var p = Math.min(1, (t - inicio) / duracao);
            var e = 1 - Math.pow(1 - p, 3); // desacelera no fim
            it.el.textContent = p < 1 ? it.antes + fmt(it.valor * e, it.casas) + it.depois : it.texto;
            if (p < 1) requestAnimationFrame(passo);
        };
        requestAnimationFrame(passo);
    };
    var obs = new IntersectionObserver(function (entradas) {
        entradas.forEach(function (e) {
            if (!e.isIntersecting) return;
            obs.unobserve(e.target);
            itens.forEach(function (it) { if (it.el === e.target) animar(it); });
        });
    }, { threshold: 0.6 });
    itens.forEach(function (it) { obs.observe(it.el); });
})();
