"""Cria ou atualiza o arquivo de contas das secretárias (CRM_AGENTS_FILE).

Uso, na VPS do CRM:
    sudo python3 crm-contas.py /etc/semdor-crm/accounts.json ana "Ana • Recepção"
A senha é pedida no terminal (não aparece na tela e não vai para o histórico do shell).
A PRIMEIRA conta do arquivo nasce administradora da equipe; as outras, atendentes — os
perfis mudam depois na tela Equipe do CRM. Reinicie o serviço para valer.

O hash é o formato V3 do ASP.NET Core Identity (PBKDF2-HMAC-SHA512, 100.000 iterações,
sal de 16 bytes), o MESMO que o CRM confere no login. A senha nunca é gravada.
"""
import base64, getpass, hashlib, json, os, re, secrets, struct, sys
from pathlib import Path

ITERACOES = 100_000

def hash_senha(senha: str, sal: bytes | None = None) -> str:
    sal = sal or secrets.token_bytes(16)
    chave = hashlib.pbkdf2_hmac('sha512', senha.encode('utf-8'), sal, ITERACOES, 32)
    # 0x01 = formato V3; PRF 2 = HMACSHA512; iterações; tamanho do sal (big-endian).
    return base64.b64encode(b'\x01' + struct.pack('>III', 2, ITERACOES, len(sal)) + sal + chave).decode()

def grupo_do_servico(arquivo: Path) -> int:
    import grp
    try: return grp.getgrnam('semdor-crm').gr_gid
    except KeyError: return arquivo.parent.stat().st_gid

def main(argv):
    if len(argv) != 4:
        print(__doc__); return 2
    arquivo, ident, nome = Path(argv[1]), argv[2].strip(), argv[3].strip()
    if not re.fullmatch(r'[a-z0-9][a-z0-9._-]{1,31}', ident):
        print('Identificador: letras minúsculas, números, ponto, hífen; 2 a 32 caracteres.'); return 2
    if not 2 <= len(nome) <= 80:
        print('Nome de exibição: 2 a 80 caracteres.'); return 2
    senha = getpass.getpass('Senha (mínimo 12 caracteres): ')
    if len(senha) < 12 or senha != getpass.getpass('Repita a senha: '):
        print('Senha curta ou diferente na repetição. Nada foi gravado.'); return 1
    contas = json.loads(arquivo.read_text(encoding='utf-8')) if arquivo.exists() else []
    nova = {'Id': ident, 'Name': nome, 'PasswordHash': hash_senha(senha)}
    # Mesmo id = troca de senha ou de nome, NO MESMO LUGAR: a ordem decide quem é a
    # administradora (a primeira), e mover a conta para o fim mudaria isso em silêncio.
    posicao = next((i for i, c in enumerate(contas) if c.get('Id') == ident), None)
    if posicao is None: contas.append(nova)
    else: contas[posicao] = nova
    temporario = arquivo.with_suffix('.tmp')
    temporario.write_text(json.dumps(contas, ensure_ascii=False, indent=2), encoding='utf-8')
    os.chmod(temporario, 0o640)
    # O serviço roda como semdor-crm e lê o arquivo pelo GRUPO: sob sudo o temporário nasce
    # root:root e o serviço não subiria mais. Herda o dono do arquivo antigo; arquivo novo
    # nasce root:semdor-crm. Sem root, quem roda já é o dono e nada muda.
    if os.geteuid() == 0:
        ref = arquivo.stat() if arquivo.exists() else None
        os.chown(temporario, ref.st_uid if ref else 0, ref.st_gid if ref else grupo_do_servico(arquivo))
    temporario.replace(arquivo)
    papel = 'administradora' if contas[0]['Id'] == ident else 'atendente (mude em Equipe)'
    print(f'Conta "{ident}" gravada em {arquivo} — {len(contas)} conta(s); esta é {papel}. Reinicie o serviço.')
    return 0

if __name__ == '__main__':
    sys.exit(main(sys.argv))
