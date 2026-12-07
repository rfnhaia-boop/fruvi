namespace Fruvi.Domain.Enums;

public enum OrderStage
{
    // Fila de entrada (antes da separação). Valores negativos para não mexer nos números 0-3 que o app já usa.
    Recusado = -3,
    Novo = -2,        // chegou e aguarda aceite
    Agendado = -1,    // aceito; espera o dia da entrega
    Separacao = 0,
    Conferencia = 1,  // separação concluída, pronto para sair
    EmRota = 2,
    Entregue = 3
}

public enum CouponType
{
    Fixed = 0,
    Percentage = 1,
    FreeShipping = 2
}

public enum InteractionEventType
{
    ViewProduct = 0,
    AddToCart = 1,
    RemoveFromCart = 2,
    Favorite = 3,
    Unfavorite = 4,
    Search = 5,
    Purchase = 6,
    QuizCompleted = 7
}

public enum RipenessPreference
{
    Hoje = 0,
    Ideal = 1,
    Semana = 2
}
