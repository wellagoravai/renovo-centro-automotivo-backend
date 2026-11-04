using AutoMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RenovoWorkshop.Api.DTOs;
using RenovoWorkshop.Api.Helpers;
using RenovoWorkshop.Domain.Constants;
using RenovoWorkshop.Domain.Entities;
using RenovoWorkshop.Infrastructure.Persistence;

namespace RenovoWorkshop.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly RenovoWorkshopDbContext _context;
    private readonly IMapper _mapper;

    public UsersController(RenovoWorkshopDbContext context, IMapper mapper)
    {
        _context = context;
        _mapper = mapper;
    }

    [HttpGet]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> GetAll([FromQuery] string? search = null, [FromQuery] string? role = null)
    {
        var query = _context.Users.AsQueryable();

        if (!string.IsNullOrWhiteSpace(role))
        {
            query = query.Where(u => u.Role == role);
        }

        var users = await query.OrderByDescending(u => u.CreatedAt).ToListAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            users = users.Where(u =>
                SearchNormalizer.Contains(u.UserName, term) ||
                SearchNormalizer.Contains(u.Email, term) ||
                SearchNormalizer.Contains(u.FullName, term)).ToList();
        }

        var userDtos = _mapper.Map<List<UserDto>>(users);
        return Ok(userDtos);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var user = await _context.Users.FindAsync(id);
        if (user is null) return NotFound();

        var userDto = _mapper.Map<UserDto>(user);
        return Ok(userDto);
    }

    [HttpPost]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> Create([FromBody] CreateUserDto createUserDto)
    {
        if (createUserDto.Password.Length < AuthController.MinPasswordLength)
            return BadRequest(new { message = $"A senha deve ter pelo menos {AuthController.MinPasswordLength} caracteres." });

        if (await _context.Users.AnyAsync(u => u.UserName == createUserDto.UserName))
            return Conflict(new { message = "Nome de usuário já existe." });

        if (await _context.Users.AnyAsync(u => u.Email == createUserDto.Email))
            return Conflict(new { message = "Email já cadastrado." });

        var user = _mapper.Map<ApplicationUser>(createUserDto);
        user.Id = Guid.NewGuid();
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(createUserDto.Password);
        user.CreatedAt = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(user.Permissions))
        {
            user.Permissions = string.Join(",", UserPermissions.ForRole(user.Role));
        }

        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        var userDto = _mapper.Map<UserDto>(user);
        return CreatedAtAction(nameof(GetById), new { id = user.Id }, userDto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserDto updateUserDto)
    {
        if (!string.IsNullOrWhiteSpace(updateUserDto.Password) && updateUserDto.Password.Length < AuthController.MinPasswordLength)
            return BadRequest(new { message = $"A senha deve ter pelo menos {AuthController.MinPasswordLength} caracteres." });

        var user = await _context.Users.FindAsync(id);
        if (user is null) return NotFound();

        if (user.UserName != updateUserDto.UserName && await _context.Users.AnyAsync(u => u.UserName == updateUserDto.UserName))
            return Conflict(new { message = "Nome de usuário já existe." });

        if (user.Email != updateUserDto.Email && await _context.Users.AnyAsync(u => u.Email == updateUserDto.Email))
            return Conflict(new { message = "Email já cadastrado." });

        _mapper.Map(updateUserDto, user);

        if (!string.IsNullOrWhiteSpace(updateUserDto.Password))
        {
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(updateUserDto.Password);
        }

        if (string.IsNullOrWhiteSpace(user.Permissions))
        {
            user.Permissions = string.Join(",", UserPermissions.ForRole(user.Role));
        }

        await _context.SaveChangesAsync();

        var userDto = _mapper.Map<UserDto>(user);
        return Ok(userDto);
    }

    [HttpPatch("{id:guid}/toggle-status")]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> ToggleStatus(Guid id)
    {
        var user = await _context.Users.FindAsync(id);
        if (user is null) return NotFound();

        user.IsActive = !user.IsActive;
        await _context.SaveChangesAsync();

        var userDto = _mapper.Map<UserDto>(user);
        return Ok(userDto);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "CanManageUsers")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var user = await _context.Users.FindAsync(id);
        if (user is null) return NotFound();

        _context.Users.Remove(user);
        await _context.SaveChangesAsync();

        return NoContent();
    }

    [HttpGet("roles")]
    public async Task<IActionResult> GetRoles()
    {
        var roles = UserRoles.All.Select(r => new { Value = r, Label = r }).ToList();
        return Ok(roles);
    }

    // Listagem enxuta (sem email/permissões) para preencher combos de atribuição
    // (ex.: "Atribuir a" numa OS) sem exigir a policy CanManageUsers.
    [HttpGet("assignable")]
    public async Task<IActionResult> GetAssignable([FromQuery] string? role = null)
    {
        var query = _context.Users.Where(u => u.IsActive).AsQueryable();

        if (!string.IsNullOrWhiteSpace(role))
            query = query.Where(u => u.Role == role);

        var users = await query
            .OrderBy(u => u.FullName)
            .Select(u => new { u.Id, u.FullName, u.Role })
            .ToListAsync();

        return Ok(users);
    }
}