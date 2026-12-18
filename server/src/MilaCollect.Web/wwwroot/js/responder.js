/*
 * MilaCollect — questionário pelo link (/r/{slug}).
 * Desenha o FormDefinition (o mesmo JSON do app) e aplica as mesmas regras do app
 * (Question.IsVisible, IsAnswered, ValidateAnswer, OptionsFor, numeração), sem bibliotecas.
 * Formato das respostas igual ao do app: múltipla "a;b", grade "linha=c1,c2;linha2=c", sim/nao,
 * data yyyy-MM-dd, hora HH:mm, fotos "a.jpg;b.jpg", GPS "lat|lon|precisão|yyyy-MM-ddTHH:mm:ss".
 */
(function () {
    'use strict';

    var dadosEl = document.getElementById('mc-dados');
    var raiz = document.getElementById('questionario');
    if (!dadosEl || !raiz) return;
    var D = JSON.parse(dadosEl.textContent);
    var F = D.formulario;
    var SLUG = D.slug;
    var CHAVE_RASCUNHO = 'mc_rascunho:' + SLUG + ':' + D.versao;
    var LIMIAR_BUSCA = 15, LADO_FOTO = 1600, QUALIDADE_FOTO = 0.85;
    var inicio = Date.now();

    var perguntas = [];
    F.blocks.forEach(function (b, bi) { (b.questions || []).forEach(function (q) { q._bloco = bi; perguntas.push(q); }); });
    var porId = {};
    perguntas.forEach(function (q) { porId[q.id] = q; });

    // Respostas (chave → texto), fotos (pergunta → [{nome, blob, url}]) e erros exibidos.
    var R = {};
    var fotos = {};
    var tocadas = {};
    var uid = novoUid();
    carregarRascunho();

    // ===================== Utilidades =====================

    function novoUid() {
        if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
        return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
            var r = Math.random() * 16 | 0; return (c === 'x' ? r : (r & 3 | 8)).toString(16);
        });
    }
    function el(tag, attrs, filhos) {
        var e = document.createElement(tag);
        if (attrs) for (var k in attrs) {
            var v = attrs[k];
            if (v === null || v === undefined || v === false) continue;
            if (k === 'class') e.className = v;
            else if (k === 'text') e.textContent = v;
            else if (k === 'html') e.innerHTML = v;
            else if (k.slice(0, 2) === 'on') e.addEventListener(k.slice(2), v);
            else e.setAttribute(k, v === true ? '' : v);
        }
        (filhos || []).forEach(function (f) { if (f) e.appendChild(typeof f === 'string' ? document.createTextNode(f) : f); });
        return e;
    }
    function semAcento(s) { return (s || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase(); }
    function vazio(v) { return v === undefined || v === null || String(v).trim() === ''; }
    function partes(v) { return (v || '').split(';').filter(function (x) { return x !== ''; }); }
    function pad(n) { return (n < 10 ? '0' : '') + n; }
    function agoraLocal() {
        var d = new Date();
        return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()) + 'T' + pad(d.getHours()) + ':' + pad(d.getMinutes()) + ':' + pad(d.getSeconds());
    }
    function fmtNum(n) { return String(Math.round(n * 1e10) / 1e10).replace('.', ','); }
    function fmtData(iso) { var p = iso.split('-'); return p[2] + '/' + p[1] + '/' + p[0]; }
    function ehTermo(q) { return q.type === 'Consent'; }

    // ===================== Regras (iguais às do app) =====================

    var Q = {
        temOutro: function (q) { return !!q.allowOther && (q.type === 'SingleChoice' || q.type === 'MultiChoice'); },
        valorOutro: function (q) { return vazio(q.otherValue) ? 'outro' : q.otherValue; },
        rotuloOutro: function (q) { return vazio(q.otherLabel) ? 'Outro' : q.otherLabel; },
        chaveOutro: function (q) { return vazio(q.otherCode) ? q.id + '_outro' : q.otherCode; },
        opcoes: function (q) {
            var o = (q.options || []).slice();
            if (Q.temOutro(q)) o.push({ value: Q.valorOutro(q), label: Q.rotuloOutro(q) });
            return o;
        },
        encadeada: function (q) { return q.type === 'Dropdown' && !vazio(q.listParentId); },
        opcoesPara: function (q) {
            if (!Q.encadeada(q)) return q.options || [];
            var mae = R[q.listParentId];
            if (vazio(mae)) return [];
            return (q.options || []).filter(function (o) { return o.parent === mae; });
        },
        linhas: function (q) { return q.rows || []; },
        lerGrade: function (v) {
            var m = {};
            partes(v).forEach(function (p) {
                var i = p.indexOf('=');
                if (i <= 0) return;
                var c = p.slice(i + 1).split(',').filter(Boolean);
                if (c.length) m[p.slice(0, i)] = c;
            });
            return m;
        },
        gravarGrade: function (q, m) {
            return Q.linhas(q).filter(function (r) { return m[r.value] && m[r.value].length; })
                .map(function (r) { return r.value + '=' + m[r.value].join(','); }).join(';');
        },
        visivel: function (q) {
            if (vazio(q.dependsOnQuestionId)) return true;
            var v = R[q.dependsOnQuestionId];
            if (vazio(v)) return false;
            var vs = partes(v);
            if (q.dependsOnEquals != null && vs.indexOf(q.dependsOnEquals) < 0) return false;
            if (q.dependsOnNotEquals != null && (v === q.dependsOnNotEquals || vs.indexOf(q.dependsOnNotEquals) >= 0)) return false;
            return true;
        },
        respondida: function (q, v) {
            if (vazio(v)) return false;
            if (q.type === 'ChoiceGrid' || q.type === 'CheckboxGrid') {
                var g = Q.lerGrade(v);
                return Q.linhas(q).every(function (r) { return !!g[r.value]; });
            }
            return true;
        },
        validar: function (q, v) {
            if (vazio(v)) return null;
            var val = q.validation || {};
            switch (q.type) {
                case 'Text': case 'Paragraph':
                    if (val.maxLength && v.length > val.maxLength) return 'Use no máximo ' + val.maxLength + ' caracteres (agora: ' + v.length + ').';
                    if (q.type === 'Text' && val.textFormat === 'email' && !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(v.trim())) return 'Digite um e-mail válido (ex.: nome@exemplo.com).';
                    if (q.type === 'Text' && val.textFormat === 'telefone') {
                        var dig = (v.match(/\d/g) || []).length;
                        if (dig < 8 || dig > 13 || /[^\d ()+\-.]/.test(v)) return 'Digite um telefone válido, com DDD (ex.: 69 99999-9999).';
                    }
                    return null;
                case 'Number':
                    var t = v.trim().replace(',', '.');
                    if (!/^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$/.test(t)) return 'Digite só números (ex.: 7,5).';
                    var n = parseFloat(t);
                    if (val.decimals != null) {
                        var tx = v.trim().replace('.', ','), c = tx.indexOf(','), casas = c < 0 ? 0 : tx.length - c - 1;
                        if (casas > val.decimals) return val.decimals === 0 ? 'Use só números inteiros.' : val.decimals === 1 ? 'Use no máximo 1 casa decimal.' : 'Use no máximo ' + val.decimals + ' casas decimais.';
                    }
                    if (val.min != null && n < val.min) return 'O valor mínimo é ' + fmtNum(val.min) + '.';
                    if (val.max != null && n > val.max) return 'O valor máximo é ' + fmtNum(val.max) + '.';
                    return null;
                case 'MultiChoice':
                    var k = partes(v).length;
                    if (val.minSelected && k < val.minSelected) return 'Marque pelo menos ' + val.minSelected + ' opções.';
                    if (val.maxSelected && k > val.maxSelected) return 'Marque no máximo ' + val.maxSelected + ' opções.';
                    return null;
                case 'Date':
                    if (!/^\d{4}-\d{2}-\d{2}$/.test(v)) return 'Data inválida.';
                    if (val.minDate && v < val.minDate) return 'A data deve ser a partir de ' + fmtData(val.minDate) + '.';
                    if (val.maxDate && v > val.maxDate) return 'A data deve ser até ' + fmtData(val.maxDate) + '.';
                    return null;
                case 'Photo':
                    var max = Math.min(10, Math.max(1, q.maxPhotos || 1));
                    if (partes(v).length > max) return 'No máximo ' + max + (max === 1 ? ' foto.' : ' fotos.');
                    return null;
                default: return null;
            }
        },
        // Termo respondido com "Não concordo" e sem "continuar" = recusa (encerra).
        recusou: function (q) { return ehTermo(q) && R[q.id] === 'nao' && q.consentRefusal !== 'continuar'; }
    };

    // Perguntas liberadas: tudo o que vem depois de um termo só aparece depois do aceite.
    function bloqueioTermo() {
        for (var i = 0; i < perguntas.length; i++) {
            var q = perguntas[i];
            if (!ehTermo(q) || !Q.visivel(q)) continue;
            var v = R[q.id];
            if (v === 'sim' || (v === 'nao' && q.consentRefusal === 'continuar')) continue;
            return { indice: i, pergunta: q, recusa: v === 'nao' };
        }
        return null;
    }
    function mostrar(q) {
        if (!Q.visivel(q)) return false;
        var b = bloqueioTermo();
        return !b || perguntas.indexOf(q) <= b.indice;
    }

    // ===================== Rascunho (fica no navegador) =====================

    function carregarRascunho() {
        try {
            var s = JSON.parse(localStorage.getItem(CHAVE_RASCUNHO) || 'null');
            if (s && s.respostas) { R = s.respostas; uid = s.uid || uid; }
        } catch (e) { }
    }
    var tSalvar;
    function salvarRascunho() {
        clearTimeout(tSalvar);
        tSalvar = setTimeout(function () {
            try { localStorage.setItem(CHAVE_RASCUNHO, JSON.stringify({ uid: uid, respostas: R, em: Date.now() })); } catch (e) { }
        }, 400);
    }
    function limparRascunho() { try { localStorage.removeItem(CHAVE_RASCUNHO); } catch (e) { } }

    // ===================== Desenho =====================

    var cartoes = {};     // id → elemento da pergunta
    var blocosEl = [];    // índice → seção do bloco

    function definir(q, valor, redesenhar) {
        if (vazio(valor)) delete R[q.id]; else R[q.id] = valor;
        tocadas[q.id] = true;
        // Lista encadeada: mudar a mãe apaga as filhas (vários níveis).
        perguntas.forEach(function (f) {
            if (f.listParentId === q.id && R[f.id] !== undefined) {
                var ok = Q.opcoesPara(f).some(function (o) { return o.value === R[f.id]; });
                if (!ok) { definir(f, '', true); }
            }
        });
        salvarRascunho();
        atualizar(redesenhar ? q.id : null);
    }

    function cabecalho(q) {
        var num = D.numeros && D.numeros[q.id];
        var titulo = el('h3', { class: 'r-q-titulo', id: 'titulo-' + q.id }, [
            num ? el('span', { class: 'r-num', text: num + '.' }) : null,
            el('span', { text: q.text }),
            q.required ? el('span', { class: 'r-ast', 'aria-label': 'obrigatória', text: ' *' }) : null
        ]);
        var nota = !vazio(q.note) ? el('p', { class: 'r-nota', text: q.note }) : null;
        return [titulo, nota];
    }

    function opcaoMarcavel(tipo, nome, valor, rotulo, marcado, aoMudar) {
        var input = el('input', { type: tipo, name: nome, value: valor, checked: marcado, onchange: aoMudar });
        return el('label', { class: 'r-opcao' + (marcado ? ' marcada' : '') }, [input, el('span', { text: rotulo })]);
    }

    function botoesValor(q, valores, classe) {
        var linha = el('div', { class: 'r-botoes ' + (classe || ''), role: 'radiogroup', 'aria-labelledby': 'titulo-' + q.id });
        valores.forEach(function (o) {
            var ativo = R[q.id] === o.value;
            linha.appendChild(el('button', {
                type: 'button', class: 'r-escolha' + (ativo ? ' ativa' : ''), role: 'radio', 'aria-checked': ativo ? 'true' : 'false',
                'aria-label': o.aria || o.label, html: o.html || null, text: o.html ? null : o.label,
                onclick: function () { definir(q, ativo && !q.required ? '' : o.value, true); }
            }));
        });
        return linha;
    }

    var desenhar = {
        Text: function (q, c) {
            var f = (q.validation || {}).textFormat;
            c.appendChild(el('input', {
                class: 'r-campo', type: f === 'email' ? 'email' : f === 'telefone' ? 'tel' : 'text', value: R[q.id] || '',
                maxlength: (q.validation || {}).maxLength || null, autocomplete: f === 'email' ? 'email' : f === 'telefone' ? 'tel' : 'off',
                'aria-labelledby': 'titulo-' + q.id, placeholder: 'Sua resposta',
                oninput: function (e) { definir(q, e.target.value, false); }
            }));
        },
        Paragraph: function (q, c) {
            c.appendChild(el('textarea', {
                class: 'r-campo', rows: 4, 'aria-labelledby': 'titulo-' + q.id, placeholder: 'Sua resposta',
                maxlength: (q.validation || {}).maxLength || null, text: R[q.id] || '',
                oninput: function (e) { definir(q, e.target.value, false); }
            }));
        },
        Number: function (q, c) {
            var dec = (q.validation || {}).decimals;
            c.appendChild(el('div', { class: 'r-numero' }, [
                el('input', {
                    class: 'r-campo', type: 'text', inputmode: dec === 0 ? 'numeric' : 'decimal', value: R[q.id] || '',
                    'aria-labelledby': 'titulo-' + q.id, placeholder: '0',
                    oninput: function (e) { definir(q, e.target.value, false); }
                }),
                vazio(q.unit) ? null : el('span', { class: 'r-unidade', text: q.unit })
            ]));
        },
        SingleChoice: function (q, c) {
            var lista = el('div', { class: 'r-opcoes', role: 'radiogroup', 'aria-labelledby': 'titulo-' + q.id });
            Q.opcoes(q).forEach(function (o) {
                lista.appendChild(opcaoMarcavel('radio', 'q_' + q.id, o.value, o.label, R[q.id] === o.value, function () { definir(q, o.value, true); }));
            });
            c.appendChild(lista);
            campoOutro(q, c, R[q.id] === Q.valorOutro(q));
            if (!q.required && !vazio(R[q.id]))
                c.appendChild(el('button', { type: 'button', class: 'r-limpar', text: 'Limpar seleção', onclick: function () { definir(q, '', true); } }));
        },
        MultiChoice: function (q, c) {
            var marcadas = partes(R[q.id]);
            var lista = el('div', { class: 'r-opcoes', role: 'group', 'aria-labelledby': 'titulo-' + q.id });
            Q.opcoes(q).forEach(function (o) {
                lista.appendChild(opcaoMarcavel('checkbox', 'q_' + q.id, o.value, o.label, marcadas.indexOf(o.value) >= 0, function (e) {
                    var atual = partes(R[q.id]).filter(function (x) { return x !== o.value; });
                    if (e.target.checked) atual.push(o.value);
                    // Mantém a ordem das opções.
                    var ordem = Q.opcoes(q).map(function (x) { return x.value; });
                    atual.sort(function (a, b) { return ordem.indexOf(a) - ordem.indexOf(b); });
                    definir(q, atual.join(';'), true);
                }));
            });
            c.appendChild(lista);
            campoOutro(q, c, marcadas.indexOf(Q.valorOutro(q)) >= 0);
        },
        Dropdown: function (q, c) {
            var ops = Q.opcoesPara(q);
            if (Q.encadeada(q) && vazio(R[q.listParentId])) {
                var mae = porId[q.listParentId];
                c.appendChild(el('p', { class: 'r-dica', text: 'Responda antes: ' + (mae ? mae.text : 'a pergunta anterior') + '.' }));
                return;
            }
            if (ops.length < LIMIAR_BUSCA) {
                var sel = el('select', { class: 'r-campo', 'aria-labelledby': 'titulo-' + q.id, onchange: function (e) { definir(q, e.target.value, true); } },
                    [el('option', { value: '', text: 'Escolher' })]);
                ops.forEach(function (o) { sel.appendChild(el('option', { value: o.value, text: o.label, selected: R[q.id] === o.value })); });
                c.appendChild(sel);
                return;
            }
            listaComBusca(q, c, ops);
        },
        Likert: function (q, c) {
            var ini = q.likertStart === 0 ? 0 : 1, n = Math.min(11, Math.max(2, q.likertPoints || 5));
            var vals = [];
            for (var i = ini; i <= n; i++) vals.push({ value: String(i), label: String(i) });
            c.appendChild(botoesValor(q, vals, 'r-escala'));
            c.appendChild(el('div', { class: 'r-escala-rotulos' }, [
                el('span', { text: vazio(q.likertMinLabel) ? 'Discordo totalmente' : q.likertMinLabel }),
                el('span', { text: vazio(q.likertMaxLabel) ? 'Concordo totalmente' : q.likertMaxLabel })
            ]));
        },
        Rating: function (q, c) {
            var max = Math.min(10, Math.max(3, q.ratingMax || 5));
            var icone = q.ratingIcon === 'coracao' ? ICONES.coracao : q.ratingIcon === 'joinha' ? ICONES.joinha : ICONES.estrela;
            var atual = parseInt(R[q.id] || '0', 10);
            var linha = el('div', { class: 'r-classificacao', role: 'radiogroup', 'aria-labelledby': 'titulo-' + q.id });
            for (var i = 1; i <= max; i++) (function (i) {
                linha.appendChild(el('button', {
                    type: 'button', class: 'r-icone-nota' + (i <= atual ? ' cheia' : ''), role: 'radio', 'aria-checked': i === atual ? 'true' : 'false',
                    'aria-label': i + ' de ' + max, html: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="' + icone + '"/></svg>',
                    onclick: function () { definir(q, String(i), true); }
                }));
            })(i);
            c.appendChild(linha);
        },
        YesNo: function (q, c) { c.appendChild(botoesValor(q, [{ value: 'sim', label: 'Sim' }, { value: 'nao', label: 'Não' }], 'r-simnao')); },
        Date: function (q, c) {
            var v = q.validation || {};
            c.appendChild(el('input', {
                class: 'r-campo r-curto', type: 'date', value: R[q.id] || '', min: v.minDate || null, max: v.maxDate || null,
                'aria-labelledby': 'titulo-' + q.id, onchange: function (e) { definir(q, e.target.value, false); }
            }));
        },
        Time: function (q, c) {
            c.appendChild(el('input', {
                class: 'r-campo r-curto', type: 'time', value: R[q.id] || '', 'aria-labelledby': 'titulo-' + q.id,
                onchange: function (e) { definir(q, (e.target.value || '').slice(0, 5), false); }
            }));
        },
        ChoiceGrid: function (q, c) { grade(q, c, false); },
        CheckboxGrid: function (q, c) { grade(q, c, true); },
        Photo: function (q, c) { campoFoto(q, c); },
        Location: function (q, c) { campoLocal(q, c, q.id); },
        Audio: function (q, c) {
            c.appendChild(el('p', { class: 'r-dica', text: 'A gravação de áudio só está disponível no app MilaCollect. Pelo navegador, esta pergunta fica sem resposta.' }));
        },
        Consent: function (q, c) { campoTermo(q, c); }
    };

    function campoOutro(q, c, ativo) {
        if (!Q.temOutro(q) || !ativo) return;
        var chave = Q.chaveOutro(q);
        c.appendChild(el('input', {
            class: 'r-campo r-outro', type: 'text', value: R[chave] || '', placeholder: Q.rotuloOutro(q) + ': especifique',
            'aria-label': Q.rotuloOutro(q) + ': especifique',
            oninput: function (e) { if (vazio(e.target.value)) delete R[chave]; else R[chave] = e.target.value; salvarRascunho(); }
        }));
    }

    function listaComBusca(q, c, ops) {
        var escolhida = ops.filter(function (o) { return o.value === R[q.id]; })[0];
        var caixa = el('div', { class: 'r-busca' });
        var resultado = el('div', { class: 'r-busca-lista', role: 'listbox', 'aria-labelledby': 'titulo-' + q.id });
        var info = el('p', { class: 'r-dica' });
        var busca = el('input', {
            class: 'r-campo', type: 'search', placeholder: 'Digite para buscar (' + ops.length + ' opções)', autocomplete: 'off',
            'aria-label': 'Buscar em ' + q.text, oninput: function () { filtrar(); }
        });
        function filtrar() {
            var termo = semAcento(busca.value.trim());
            var achadas = termo ? ops.filter(function (o) { return semAcento(o.label).indexOf(termo) >= 0; }) : ops;
            resultado.innerHTML = '';
            achadas.slice(0, 60).forEach(function (o) {
                resultado.appendChild(el('button', {
                    type: 'button', role: 'option', class: 'r-busca-item' + (o.value === R[q.id] ? ' ativa' : ''), text: o.label,
                    'aria-selected': o.value === R[q.id] ? 'true' : 'false', onclick: function () { definir(q, o.value, true); }
                }));
            });
            info.textContent = achadas.length === 0 ? 'Nada encontrado.' : achadas.length > 60 ? 'Mostrando 60 de ' + achadas.length + ': continue digitando.' : '';
        }
        if (escolhida) {
            caixa.appendChild(el('div', { class: 'r-escolhida' }, [
                el('span', { text: escolhida.label }),
                el('button', { type: 'button', class: 'r-limpar', text: 'Trocar', onclick: function () { definir(q, '', true); } })
            ]));
        } else {
            caixa.appendChild(busca); caixa.appendChild(resultado); caixa.appendChild(info);
            filtrar();
        }
        c.appendChild(caixa);
    }

    function grade(q, c, caixas) {
        var mapa = Q.lerGrade(R[q.id]);
        var g = el('div', { class: 'r-grade' });
        Q.linhas(q).forEach(function (linha) {
            var grupo = el('div', { class: 'r-grade-linha', role: caixas ? 'group' : 'radiogroup', 'aria-label': linha.label }, [
                el('p', { class: 'r-grade-rotulo', text: linha.label })
            ]);
            var ops = el('div', { class: 'r-grade-opcoes' });
            (q.options || []).forEach(function (col) {
                var marcada = (mapa[linha.value] || []).indexOf(col.value) >= 0;
                ops.appendChild(opcaoMarcavel(caixas ? 'checkbox' : 'radio', 'g_' + q.id + '_' + linha.value, col.value, col.label, marcada, function (e) {
                    var m = Q.lerGrade(R[q.id]);
                    if (caixas) {
                        var l = (m[linha.value] || []).filter(function (x) { return x !== col.value; });
                        if (e.target.checked) l.push(col.value);
                        var ordem = q.options.map(function (x) { return x.value; });
                        l.sort(function (a, b) { return ordem.indexOf(a) - ordem.indexOf(b); });
                        if (l.length) m[linha.value] = l; else delete m[linha.value];
                    } else m[linha.value] = [col.value];
                    definir(q, Q.gravarGrade(q, m), true);
                }));
            });
            grupo.appendChild(ops);
            g.appendChild(grupo);
        });
        c.appendChild(g);
    }

    // ----- Foto: arquivo ou câmera do celular, reduzida no próprio navegador -----
    function campoFoto(q, c) {
        var max = Math.min(10, Math.max(1, q.maxPhotos || 1));
        var lista = fotos[q.id] || [];
        // Fotos não ficam no rascunho: se a página recarregou, a resposta volta vazia.
        if (!lista.length && R[q.id]) delete R[q.id];
        var mini = el('div', { class: 'r-fotos' });
        lista.forEach(function (f, i) {
            mini.appendChild(el('div', { class: 'r-foto' }, [
                el('img', { src: f.url, alt: 'Foto ' + (i + 1) }),
                el('button', { type: 'button', class: 'r-foto-remover', 'aria-label': 'Remover foto ' + (i + 1), text: '×', onclick: function () {
                    URL.revokeObjectURL(f.url);
                    lista.splice(i, 1);
                    renomearFotos(q);
                } })
            ]));
        });
        c.appendChild(mini);
        if (lista.length < max) {
            var entrada = el('input', {
                type: 'file', accept: 'image/jpeg,image/png,image/*', multiple: max - lista.length > 1, class: 'r-arquivo', id: 'arq-' + q.id,
                onchange: function (e) { adicionarFotos(q, e.target.files, max); }
            });
            c.appendChild(el('label', { class: 'r-btn r-btn-suave', for: 'arq-' + q.id }, [
                el('span', { html: '<svg viewBox="0 0 24 24" class="r-ico" aria-hidden="true"><path d="' + ICONES.foto + '"/></svg>' }),
                lista.length ? 'Adicionar outra foto' : (max > 1 ? 'Tirar ou escolher fotos' : 'Tirar ou escolher foto')
            ]));
            c.appendChild(entrada);
        }
        c.appendChild(el('p', { class: 'r-dica', text: max > 1 ? 'Até ' + max + ' fotos.' : 'Uma foto.' }));
    }
    function renomearFotos(q) {
        var lista = fotos[q.id] || [];
        var max = Math.min(10, Math.max(1, q.maxPhotos || 1));
        lista.forEach(function (f, i) { f.nome = max > 1 ? q.id + '_' + (i + 1) + '.jpg' : q.id + '.jpg'; });
        definir(q, lista.map(function (f) { return f.nome; }).join(';'), true);
    }
    function adicionarFotos(q, arquivos, max) {
        var lista = fotos[q.id] = fotos[q.id] || [];
        var fila = Array.prototype.slice.call(arquivos || []).slice(0, max - lista.length);
        var cartao = cartoes[q.id];
        if (cartao) cartao.classList.add('r-ocupado');
        Promise.all(fila.map(reduzirFoto)).then(function (blobs) {
            blobs.forEach(function (b) { if (b) lista.push({ blob: b, url: URL.createObjectURL(b) }); });
            if (cartao) cartao.classList.remove('r-ocupado');
            renomearFotos(q);
        });
    }
    function reduzirFoto(arquivo) {
        return new Promise(function (ok) {
            var img = new Image();
            var url = URL.createObjectURL(arquivo);
            img.onload = function () {
                var w = img.naturalWidth, h = img.naturalHeight, k = Math.min(1, LADO_FOTO / Math.max(w, h));
                var cv = document.createElement('canvas');
                cv.width = Math.round(w * k); cv.height = Math.round(h * k);
                var ctx = cv.getContext('2d');
                ctx.fillStyle = '#fff'; ctx.fillRect(0, 0, cv.width, cv.height);
                ctx.drawImage(img, 0, 0, cv.width, cv.height);
                URL.revokeObjectURL(url);
                cv.toBlob(function (b) { ok(b); }, 'image/jpeg', QUALIDADE_FOTO);
            };
            img.onerror = function () { URL.revokeObjectURL(url); alert('Não foi possível abrir esta imagem. Escolha uma foto JPEG ou PNG.'); ok(null); };
            img.src = url;
        });
    }

    // ----- Localização pelo navegador (opcional) -----
    function campoLocal(q, c, chave) {
        var v = R[chave];
        var p = (v || '').split('|');
        if (v) {
            c.appendChild(el('p', { class: 'r-local' }, [
                'Latitude ' + Number(p[0]).toFixed(6).replace('.', ',') + ', longitude ' + Number(p[1]).toFixed(6).replace('.', ',') +
                (p[2] ? ' (precisão de ' + Math.round(Number(p[2])) + ' m)' : '')
            ]));
        }
        var aviso = el('p', { class: 'r-dica', role: 'status' });
        var botao = el('button', {
            type: 'button', class: 'r-btn r-btn-suave',
            html: '<svg viewBox="0 0 24 24" class="r-ico" aria-hidden="true"><path d="' + ICONES.gps + '"/></svg>' + (v ? 'Atualizar localização' : 'Usar minha localização'),
            onclick: function () {
                if (!navigator.geolocation) { aviso.textContent = 'Este navegador não informa a localização.'; return; }
                botao.disabled = true; aviso.textContent = 'Buscando a localização…';
                navigator.geolocation.getCurrentPosition(function (pos) {
                    var cdt = pos.coords;
                    var valor = cdt.latitude.toFixed(7) + '|' + cdt.longitude.toFixed(7) + '|' + (cdt.accuracy != null ? (Math.round(cdt.accuracy * 10) / 10) : '') + '|' + agoraLocal();
                    if (q) definir(q, valor, true); else { R[chave] = valor; salvarRascunho(); atualizar(chave); }
                }, function (err) {
                    botao.disabled = false;
                    aviso.textContent = err.code === 1 ? 'A localização foi negada. Você pode continuar sem ela ou liberar nas permissões do navegador.' : 'Não foi possível obter a localização agora. Tente de novo.';
                }, { enableHighAccuracy: true, timeout: 30000, maximumAge: 0 });
            }
        });
        c.appendChild(el('div', { class: 'r-acoes-linha' }, [botao,
            v && (!q || !q.required) ? el('button', { type: 'button', class: 'r-limpar', text: 'Remover', onclick: function () {
                if (q) definir(q, '', true); else { delete R[chave]; salvarRascunho(); atualizar(chave); }
            } }) : null]));
        c.appendChild(aviso);
    }

    // ----- Termo de consentimento -----
    function termoLido(q) {
        try { return localStorage.getItem('mc_termo_lido:' + SLUG + ':' + q.id) === '1'; } catch (e) { return false; }
    }
    function campoTermo(q, c) {
        c.id = 'termo-' + q.id;
        var texto = el('div', { class: 'r-termo-caixa', tabindex: '0', 'aria-label': 'Texto do termo', html: (D.termos && D.termos[q.id]) || '' });
        var exigeLeitura = !!q.requireFullRead;
        var lido = !exigeLeitura || termoLido(q);
        texto.addEventListener('scroll', function () {
            if (texto.scrollTop + texto.clientHeight >= texto.scrollHeight - 8 && exigeLeitura && !termoLido(q)) {
                try { localStorage.setItem('mc_termo_lido:' + SLUG + ':' + q.id, '1'); } catch (e) { }
                atualizar(q.id);
            }
        });
        c.appendChild(texto);
        c.appendChild(el('a', { class: 'r-link-termo', href: '/r/' + encodeURIComponent(SLUG) + '/termo?q=' + encodeURIComponent(q.id), text: 'Ler o termo completo em outra página' }));
        if (exigeLeitura && !lido)
            c.appendChild(el('p', { class: 'r-dica', text: 'Leia o termo até o fim para liberar o “Li e concordo”.' }));
        var v = R[q.id];
        var aceitar = el('button', {
            type: 'button', class: 'r-btn ' + (v === 'sim' ? 'r-btn-principal' : 'r-btn-suave'), disabled: !lido,
            'aria-pressed': v === 'sim' ? 'true' : 'false', text: v === 'sim' ? 'Li e concordo ✓' : 'Li e concordo',
            onclick: function () { R[q.id + '__em'] = agoraLocal(); definir(q, 'sim', true); }
        });
        var recusar = el('button', {
            type: 'button', class: 'r-btn ' + (v === 'nao' ? 'r-btn-perigo' : 'r-btn-claro'),
            'aria-pressed': v === 'nao' ? 'true' : 'false', text: 'Não concordo em participar',
            onclick: function () { R[q.id + '__em'] = agoraLocal(); definir(q, 'nao', true); }
        });
        c.appendChild(el('div', { class: 'r-acoes-linha' }, [aceitar, recusar]));
        if (Q.recusou(q)) {
            c.appendChild(el('div', { class: 'r-recusa' }, [
                el('p', { text: 'Tudo bem. Sua decisão será registrada e nenhuma outra pergunta será feita.' }),
                el('button', { type: 'button', class: 'r-btn r-btn-principal', text: 'Registrar e encerrar', onclick: function () { enviar(true); } })
            ]));
        }
    }

    function desenharPergunta(q) {
        var c = el('section', { class: 'r-cartao r-pergunta', 'data-id': q.id, 'aria-labelledby': 'titulo-' + q.id });
        cabecalho(q).forEach(function (x) { if (x) c.appendChild(x); });
        (desenhar[q.type] || function (qq, cc) { cc.appendChild(el('p', { class: 'r-dica', text: 'Tipo de pergunta não disponível no navegador.' })); })(q, c);
        var erro = el('p', { class: 'r-erro', role: 'alert', id: 'erro-' + q.id });
        c.appendChild(erro);
        return c;
    }

    // Monta toda a página uma vez; depois só redesenha a pergunta alterada e mostra/esconde as outras.
    var rodapeEl, honeypot, enviarBtn, faltaEl, localEntrevista;
    function montar() {
        raiz.innerHTML = '';
        F.blocks.forEach(function (b, bi) {
            var corpo = el('div', { class: 'r-bloco-corpo', id: 'bloco-' + bi });
            var temTitulo = !vazio(b.title) && F.blocks.length > 1;
            var sec = el('div', { class: 'r-bloco' });
            if (temTitulo) {
                var botao = el('button', {
                    type: 'button', class: 'r-bloco-titulo', 'aria-expanded': 'true', 'aria-controls': 'bloco-' + bi,
                    html: '<span>' + escapar(b.title) + '</span><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M7.41 8.59 12 13.17l4.59-4.58L18 10l-6 6-6-6z"/></svg>',
                    onclick: function () {
                        var aberto = botao.getAttribute('aria-expanded') === 'true';
                        botao.setAttribute('aria-expanded', aberto ? 'false' : 'true');
                        corpo.hidden = aberto;
                    }
                });
                sec.appendChild(botao);
            }
            (b.questions || []).forEach(function (q) {
                var c = desenharPergunta(q);
                cartoes[q.id] = c;
                corpo.appendChild(c);
            });
            sec.appendChild(corpo);
            blocosEl[bi] = sec;
            raiz.appendChild(sec);
        });

        if (F.recordLocation) {
            localEntrevista = el('section', { class: 'r-cartao r-pergunta' }, [
                el('h3', { class: 'r-q-titulo', text: 'Localização (opcional)' }),
                el('p', { class: 'r-nota', text: 'Quem criou a pesquisa pediu o local da resposta. Compartilhar é opcional.' })
            ]);
            campoLocal(null, localEntrevista, '_loc_entrevista');
            raiz.appendChild(localEntrevista);
        }

        honeypot = el('input', { type: 'text', name: 'website', tabindex: '-1', autocomplete: 'off', 'aria-hidden': 'true' });
        faltaEl = el('p', { class: 'r-falta', role: 'status' });
        enviarBtn = el('button', { type: 'button', class: 'r-btn r-btn-principal r-enviar', text: 'Enviar respostas', onclick: function () { enviar(false); } });
        rodapeEl = el('div', { class: 'r-rodape' }, [
            el('label', { class: 'r-isca', 'aria-hidden': 'true' }, ['Não preencha: ', honeypot]),
            faltaEl, enviarBtn,
            el('p', { class: 'r-dica', text: 'Suas respostas ficam salvas neste navegador até o envio.' })
        ]);
        raiz.appendChild(rodapeEl);
        atualizar(null);
    }

    function escapar(s) { var d = document.createElement('div'); d.textContent = s; return d.innerHTML; }

    function atualizar(redesenharId) {
        if (redesenharId && cartoes[redesenharId]) {
            var antigo = cartoes[redesenharId];
            var novo = desenharPergunta(porId[redesenharId]);
            antigo.parentNode.replaceChild(novo, antigo);
            cartoes[redesenharId] = novo;
        }
        if (redesenharId === '_loc_entrevista' && localEntrevista) {
            var novoLocal = el('section', { class: 'r-cartao r-pergunta' }, [
                el('h3', { class: 'r-q-titulo', text: 'Localização (opcional)' }),
                el('p', { class: 'r-nota', text: 'Quem criou a pesquisa pediu o local da resposta. Compartilhar é opcional.' })
            ]);
            campoLocal(null, novoLocal, '_loc_entrevista');
            localEntrevista.parentNode.replaceChild(novoLocal, localEntrevista);
            localEntrevista = novoLocal;
        }
        // Listas encadeadas dependem da mãe: redesenha as filhas visíveis.
        perguntas.forEach(function (f) {
            if (redesenharId && f.listParentId === redesenharId && cartoes[f.id]) {
                var n = desenharPergunta(f);
                cartoes[f.id].parentNode.replaceChild(n, cartoes[f.id]);
                cartoes[f.id] = n;
            }
        });

        var bloqueio = bloqueioTermo();
        perguntas.forEach(function (q) { cartoes[q.id].hidden = !mostrar(q); });
        blocosEl.forEach(function (sec, bi) {
            var algum = (F.blocks[bi].questions || []).some(function (q) { return mostrar(q); });
            sec.hidden = !algum;
        });
        // Mostra os erros só das perguntas já mexidas.
        perguntas.forEach(function (q) {
            var e = cartoes[q.id].querySelector('.r-erro');
            var msg = tocadas[q.id] ? Q.validar(q, R[q.id]) : null;
            e.textContent = msg || '';
            cartoes[q.id].classList.toggle('r-com-erro', !!msg);
        });
        var termoPendente = bloqueio && !bloqueio.recusa;
        var recusa = bloqueio && bloqueio.recusa;
        if (localEntrevista) localEntrevista.hidden = !!bloqueio;
        rodapeEl.hidden = !!recusa;
        var falta = pendencias();
        if (termoPendente) faltaEl.textContent = 'Responda ao termo de consentimento para continuar.';
        else faltaEl.textContent = falta.length ? (falta.length === 1 ? 'Falta 1 resposta obrigatória ou a corrigir.' : 'Faltam ' + falta.length + ' respostas obrigatórias ou a corrigir.') : '';
        enviarBtn.disabled = !!termoPendente;
    }

    function pendencias() {
        return perguntas.filter(function (q) {
            if (!mostrar(q)) return false;
            if (ehTermo(q)) return !(R[q.id] === 'sim' || (R[q.id] === 'nao' && q.consentRefusal === 'continuar'));
            if (q.required && q.type !== 'Audio' && !Q.respondida(q, R[q.id])) return true;
            return !!Q.validar(q, R[q.id]);
        });
    }

    // ===================== Envio =====================

    var enviando = false;
    function enviar(recusa) {
        if (enviando) return;
        var falta = recusa ? [] : pendencias();
        if (falta.length) {
            falta.forEach(function (q) {
                tocadas[q.id] = true;
                if (q.required && !Q.respondida(q, R[q.id])) {
                    var e = cartoes[q.id].querySelector('.r-erro');
                    e.textContent = q.type === 'ChoiceGrid' || q.type === 'CheckboxGrid' ? 'Responda todas as linhas.' : 'Esta pergunta é obrigatória.';
                    cartoes[q.id].classList.add('r-com-erro');
                }
            });
            perguntas.forEach(function (q) { if (!cartoes[q.id].querySelector('.r-erro').textContent) atualizarErro(q); });
            var primeiro = cartoes[falta[0].id];
            var bloco = primeiro.closest('.r-bloco-corpo');
            if (bloco && bloco.hidden) { bloco.hidden = false; var bt = bloco.previousSibling; if (bt) bt.setAttribute('aria-expanded', 'true'); }
            primeiro.scrollIntoView({ behavior: 'smooth', block: 'center' });
            var foco = primeiro.querySelector('input,select,textarea,button');
            if (foco) setTimeout(function () { foco.focus({ preventScroll: true }); }, 400);
            return;
        }
        // Só as respostas visíveis (como o app: pergunta oculta = vazio).
        var resp = {};
        Object.keys(R).forEach(function (k) {
            var q = porId[k];
            if (q && !mostrar(q)) return;
            var dono = k.indexOf('__') > 0 ? porId[k.slice(0, k.indexOf('__'))] : null;
            if (dono && !mostrar(dono)) return;
            var outroDe = perguntas.filter(function (p) { return Q.temOutro(p) && Q.chaveOutro(p) === k; })[0];
            if (outroDe && (!mostrar(outroDe) || partes(R[outroDe.id]).indexOf(Q.valorOutro(outroDe)) < 0)) return;
            if (recusa && q && !ehTermo(q)) return;
            if (!vazio(R[k])) resp[k] = String(R[k]);
        });
        if (recusa) Object.keys(resp).forEach(function (k) { if (k.indexOf('__em') < 0 && !(porId[k] && ehTermo(porId[k]))) delete resp[k]; });

        enviando = true;
        mostrarEnviando('Enviando suas respostas…');
        fetch('/api/public/' + encodeURIComponent(SLUG) + '/responses', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ responseUid: uid, answers: resp, website: honeypot.value, elapsedMs: Date.now() - inicio, refused: !!recusa })
        }).then(function (r) {
            return r.json().catch(function () { return {}; }).then(function (j) { return { ok: r.ok, status: r.status, j: j }; });
        }).then(function (res) {
            if (!res.ok) throw falha(res);
            var pendentes = (res.j && res.j.pendingUploads) || [];
            return enviarFotos(pendentes).then(function (erros) { concluir(res.j && res.j.finalMessage, erros, recusa); });
        }).catch(function (e) {
            enviando = false;
            esconderEnviando();
            alert(e && e.message ? e.message : 'Não foi possível enviar agora. Confira a internet e tente de novo: suas respostas continuam aqui.');
        });
    }
    function atualizarErro(q) {
        var msg = tocadas[q.id] ? Q.validar(q, R[q.id]) : null;
        cartoes[q.id].querySelector('.r-erro').textContent = msg || '';
    }
    function falha(res) {
        if (res.status === 429) return new Error('Muitos envios seguidos deste endereço. Aguarde alguns minutos e tente de novo: suas respostas continuam aqui.');
        return new Error((res.j && res.j.mensagem) || 'Não foi possível enviar agora. Tente de novo em instantes.');
    }
    function enviarFotos(nomes) {
        var todas = {};
        Object.keys(fotos).forEach(function (id) { (fotos[id] || []).forEach(function (f) { todas[f.nome] = f.blob; }); });
        var erros = 0, i = 0;
        function proxima() {
            if (i >= nomes.length) return Promise.resolve(erros);
            var nome = nomes[i++];
            var blob = todas[nome];
            if (!blob) { erros++; return proxima(); }
            mostrarEnviando('Enviando foto ' + i + ' de ' + nomes.length + '…');
            return fetch('/api/public/' + encodeURIComponent(SLUG) + '/responses/' + uid + '/media?name=' + encodeURIComponent(nome), {
                method: 'POST', headers: { 'Content-Type': 'image/jpeg' }, body: blob
            }).then(function (r) { if (!r.ok) erros++; }, function () { erros++; }).then(proxima);
        }
        return proxima();
    }
    function concluir(mensagem, errosFotos, recusa) {
        limparRascunho();
        esconderEnviando();
        Object.keys(fotos).forEach(function (id) { (fotos[id] || []).forEach(function (f) { URL.revokeObjectURL(f.url); }); });
        raiz.innerHTML = '';
        var capa = document.querySelector('.r-capa .r-obrigatorio-legenda');
        if (capa) capa.remove();
        raiz.appendChild(el('section', { class: 'r-cartao r-obrigado', role: 'status' }, [
            el('div', { class: 'r-obrigado-icone', html: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z"/></svg>' }),
            el('h2', { text: recusa ? 'Decisão registrada' : 'Respostas enviadas!' }),
            el('p', { text: !vazio(mensagem) ? mensagem : (recusa ? 'Obrigado pela atenção.' : 'Obrigado por participar.') }),
            errosFotos ? el('p', { class: 'r-dica', text: errosFotos === 1 ? 'Uma foto não pôde ser enviada; as respostas foram registradas.' : errosFotos + ' fotos não puderam ser enviadas; as respostas foram registradas.' }) : null,
            el('button', { type: 'button', class: 'r-btn r-btn-suave', text: 'Responder de novo', onclick: function () { location.reload(); } })
        ]));
        window.scrollTo({ top: 0, behavior: 'smooth' });
    }
    var veu;
    function mostrarEnviando(texto) {
        if (!veu) { veu = el('div', { class: 'r-veu', role: 'status', 'aria-live': 'assertive' }, [el('div', { class: 'r-veu-caixa' }, [el('span', { class: 'r-giro' }), el('p')])]); document.body.appendChild(veu); }
        veu.querySelector('p').textContent = texto;
        veu.hidden = false;
    }
    function esconderEnviando() { if (veu) veu.hidden = true; }

    var ICONES = {
        estrela: 'M12 17.27 18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z',
        coracao: 'M12 21.35l-1.45-1.32C5.4 15.36 2 12.28 2 8.5 2 5.42 4.42 3 7.5 3c1.74 0 3.41.81 4.5 2.09C13.09 3.81 14.76 3 16.5 3 19.58 3 22 5.42 22 8.5c0 3.78-3.4 6.86-8.55 11.54L12 21.35z',
        joinha: 'M1 21h4V9H1v12zm22-11c0-1.1-.9-2-2-2h-6.31l.95-4.57.03-.32c0-.41-.17-.79-.44-1.06L14.17 1 7.59 7.59C7.22 7.95 7 8.45 7 9v10c0 1.1.9 2 2 2h9c.83 0 1.54-.5 1.84-1.22l3.02-7.05c.09-.23.14-.47.14-.73v-2z',
        foto: 'M12 15.2a3.2 3.2 0 1 0 0-6.4 3.2 3.2 0 0 0 0 6.4zM9 2 7.17 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2h-3.17L15 2H9zm3 15c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5z',
        gps: 'M12 2C8.13 2 5 5.13 5 9c0 5.25 7 13 7 13s7-7.75 7-13c0-3.87-3.13-7-7-7zm0 9.5a2.5 2.5 0 0 1 0-5 2.5 2.5 0 0 1 0 5z'
    };

    // Voltando da página do termo (leitura completa): libera o "Li e concordo".
    function reverTermos() { perguntas.forEach(function (q) { if (ehTermo(q) && q.requireFullRead && cartoes[q.id]) atualizar(q.id); }); }
    window.addEventListener('pageshow', reverTermos);
    window.addEventListener('storage', reverTermos);
    document.addEventListener('visibilitychange', function () { if (!document.hidden) reverTermos(); });

    montar();
})();
